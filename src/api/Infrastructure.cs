using System.Data;
using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Data.Sqlite;

namespace Saas.Api;

public sealed class Rule(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public static Rule Bad(string code, string message) => new(400, code, message);
    public static Rule Forbidden(string code, string message) => new(403, code, message);
    public static Rule Missing(string code, string message) => new(404, code, message);
    public static Rule Conflict(string code, string message) => new(409, code, message);

    public static Task Write(HttpContext ctx, int status, string code, string message) =>
        Results.Problem(statusCode: status, title: message, detail: message,
            extensions: new Dictionary<string, object?> { ["code"] = code, ["correlationId"] = ctx.TraceIdentifier })
            .ExecuteAsync(ctx);
}

public sealed class Db(string? connectionString)
{
    private readonly string? source = string.IsNullOrWhiteSpace(connectionString) ? null :
        new SqliteConnectionStringBuilder(connectionString)
        {
            ForeignKeys = true, Pooling = false
        }.ToString();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<SqliteConnection> Open(CancellationToken ct = default)
    {
        var db = new SqliteConnection(source ?? throw new InvalidOperationException("Configure ConnectionStrings__Saas."));
        try
        {
            await db.OpenAsync(ct);
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    public static async Task<IResult> Tx(SqliteConnection db, Func<SqliteTransaction, Task<IResult>> work, bool readOnly = false)
    {
        // Acquire SQLite's write reservation before reading state that determines an update.
        await using var tx = db.BeginTransaction(deferred: readOnly);
        var result = await work(tx);
        if (result is IStatusCodeHttpResult { StatusCode: >= 400 }) await tx.RollbackAsync();
        else await tx.CommitAsync();
        return result;
    }

    public static async Task RequireTenant(SqliteConnection db, SqliteTransaction tx, Guid tenantId)
    {
        if (!await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM tenants WHERE id=@TenantId)", new { TenantId = tenantId }, tx))
            throw Rule.Missing("tenant_not_found", "テナントが見つかりません。");
    }

    public static Task Audit(SqliteConnection db, SqliteTransaction tx, HttpContext ctx,
        string operation, string entity, Guid entityId, object? before, object? after, DateTimeOffset now) =>
        Audit(db, tx, ctx.User.Identity?.Name ?? "demo", ctx.TraceIdentifier, operation, entity, entityId, before, after, now);

    internal static Task Audit(SqliteConnection db, SqliteTransaction tx, string actor, string correlation,
        string operation, string entity, Guid entityId, object? before, object? after, DateTimeOffset now) =>
        db.ExecuteAsync("""
            INSERT INTO audit_logs(id,actor,operation,entity,entity_id,occurred_at,before_data,after_data,correlation_id)
            VALUES (@Id,@Actor,@Operation,@Entity,@EntityId,@Now,@Previous,@Next,@Correlation)
            """, new
        {
            Id = Guid.NewGuid(), Actor = actor, Operation = operation, Entity = entity, EntityId = entityId,
            Now = now, Correlation = correlation,
            Previous = before is null ? null : Json(before), Next = after is null ? null : Json(after)
        }, tx);

    public static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);
    public static T? FromJson<T>(string value) => JsonSerializer.Deserialize<T>(value, JsonOptions);
    public static JsonElement ReadJson(string value) => JsonSerializer.Deserialize<JsonElement>(value);

    public static (long Skip, int Take) Paging(int? page, int? pageSize)
    {
        var take = pageSize ?? 50;
        if (page is < 1 || take is < 1 or > 100)
            throw Rule.Bad("invalid_page", "ページ番号は1以上、ページサイズは1〜100にしてください。");
        return ((long)((page ?? 1) - 1) * take, take);
    }

    public async Task Migrate()
    {
        await using var db = await Open();
        await using var tx = db.BeginTransaction(deferred: false);
        await db.ExecuteAsync("""
            CREATE TABLE IF NOT EXISTS schema_migrations (name TEXT PRIMARY KEY, applied_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
            """, transaction: tx);
        var assembly = typeof(Db).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Saas.Api.Migrations.Sqlite.")).Order(StringComparer.Ordinal))
        {
            if (await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM schema_migrations WHERE name=@Name)", new { Name = name }, tx))
                continue;
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            await db.ExecuteAsync(await reader.ReadToEndAsync(), transaction: tx);
            await db.ExecuteAsync("INSERT INTO schema_migrations(name) VALUES (@Name)", new { Name = name }, tx);
            Console.WriteLine($"Applied {name}");
        }
        await tx.CommitAsync();
    }
}

public static class Clock
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
    public static DateOnly Month(DateTimeOffset value) =>
        new(TimeZoneInfo.ConvertTime(value, Tokyo).Year, TimeZoneInfo.ConvertTime(value, Tokyo).Month, 1);
    public static DateTimeOffset Start(DateOnly month) =>
        new(TimeZoneInfo.ConvertTimeToUtc(month.ToDateTime(TimeOnly.MinValue), Tokyo), TimeSpan.Zero);
    internal static DateTimeOffset AuditDayStart(DateOnly date)
    {
        var midnight = date.ToDateTime(TimeOnly.MinValue);
        // Historical Tokyo DST started with a one-hour gap at midnight.
        if (Tokyo.IsInvalidTime(midnight))
            midnight = midnight.AddHours(1);
        if (Tokyo.IsAmbiguousTime(midnight))
            return new DateTimeOffset(midnight, Tokyo.GetAmbiguousTimeOffsets(midnight).Max()).ToUniversalTime();
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(midnight, Tokyo), TimeSpan.Zero);
    }

    public static DateOnly ParseMonth(string? value) =>
        DateOnly.TryParseExact($"{value}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
            && month.Year is >= 2 and <= 9998 ? month : throw Rule.Bad("invalid_month", "対象月をYYYY-MMで指定してください。");
    public static string Format(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}

internal sealed class DemoTickets(IMemoryCache cache) : ITicketStore
{
    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        var key = Guid.NewGuid().ToString("N");
        await RenewAsync(key, ticket);
        return key;
    }
    public Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        cache.Set(key, ticket, ticket.Properties.ExpiresUtc ?? DateTimeOffset.UtcNow.AddHours(4));
        return Task.CompletedTask;
    }
    public Task<AuthenticationTicket?> RetrieveAsync(string key) => Task.FromResult(cache.Get<AuthenticationTicket>(key));
    public Task RemoveAsync(string key)
    {
        cache.Remove(key);
        return Task.CompletedTask;
    }
}

internal sealed class DateOnlyHandler : SqlMapper.TypeHandler<DateOnly>
{
    public override DateOnly Parse(object value) => DateOnly.ParseExact((string)value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    public override void SetValue(IDbDataParameter parameter, DateOnly value)
    {
        parameter.DbType = DbType.String;
        parameter.Value = value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

internal sealed class UtcTimestampHandler : SqlMapper.TypeHandler<DateTimeOffset>
{
    public override DateTimeOffset Parse(object value) => DateTimeOffset.ParseExact((string)value, "O", CultureInfo.InvariantCulture);
    public override void SetValue(IDbDataParameter parameter, DateTimeOffset value)
    {
        parameter.DbType = DbType.String;
        parameter.Value = value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    }
}

internal sealed class GuidHandler : SqlMapper.TypeHandler<Guid>
{
    public override Guid Parse(object value) => Guid.Parse((string)value);
    public override void SetValue(IDbDataParameter parameter, Guid value)
    {
        parameter.DbType = DbType.String;
        parameter.Value = value.ToString("D");
    }
}
