using System.Data;
using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;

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
    private readonly NpgsqlDataSource? source = string.IsNullOrWhiteSpace(connectionString)
        ? null : NpgsqlDataSource.Create(connectionString);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<NpgsqlConnection> Open(CancellationToken ct = default) =>
        await (source ?? throw new InvalidOperationException("Configure ConnectionStrings__Saas.")).OpenConnectionAsync(ct);

    public static async Task<IResult> Tx(NpgsqlConnection db, Func<NpgsqlTransaction, Task<IResult>> work)
    {
        await using var tx = await db.BeginTransactionAsync();
        var result = await work(tx);
        if (result is IStatusCodeHttpResult { StatusCode: >= 400 }) await tx.RollbackAsync();
        else await tx.CommitAsync();
        return result;
    }

    public static async Task LockTenant(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenantId)
    {
        if (await db.QuerySingleOrDefaultAsync<Guid?>("SELECT id FROM tenants WHERE id=@tenantId FOR UPDATE", new { tenantId }, tx) is null)
            throw Rule.Missing("tenant_not_found", "テナントが見つかりません。");
    }

    public static Task LockMonth(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenantId, DateOnly month) =>
        db.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))",
            new { key = $"billing:{tenantId:D}:{month:yyyy-MM-dd}" }, tx);

    public static Task Audit(NpgsqlConnection db, NpgsqlTransaction tx, HttpContext ctx,
        string operation, string entity, Guid entityId, object? before, object? after, DateTimeOffset now) =>
        Audit(db, tx, ctx.User.Identity?.Name ?? "demo", ctx.TraceIdentifier, operation, entity, entityId, before, after, now);

    internal static Task Audit(NpgsqlConnection db, NpgsqlTransaction tx, string actor, string correlation,
        string operation, string entity, Guid entityId, object? before, object? after, DateTimeOffset now) =>
        db.ExecuteAsync("""
            INSERT INTO audit_logs(id,actor,operation,entity,entity_id,occurred_at,before_data,after_data,correlation_id)
            VALUES (@id,@actor,@operation,@entity,@entityId,@now,CAST(@previous AS jsonb),CAST(@next AS jsonb),@correlation)
            """, new
        {
            id = Guid.NewGuid(), actor, operation, entity, entityId, now, correlation,
            previous = before is null ? null : Json(before), next = after is null ? null : Json(after)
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
        await using var tx = await db.BeginTransactionAsync();
        await db.ExecuteAsync("""
            SELECT pg_advisory_xact_lock(8081202601);
            CREATE TABLE IF NOT EXISTS schema_migrations (name text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now());
            """, transaction: tx);
        var assembly = typeof(Db).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Saas.Api.Migrations.")).Order(StringComparer.Ordinal))
        {
            if (await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM schema_migrations WHERE name=@name)", new { name }, tx))
                continue;
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            await db.ExecuteAsync(await reader.ReadToEndAsync(), transaction: tx);
            await db.ExecuteAsync("INSERT INTO schema_migrations(name) VALUES (@name)", new { name }, tx);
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
    public override DateOnly Parse(object value) => value is DateOnly date ? date : DateOnly.FromDateTime((DateTime)value);
    public override void SetValue(IDbDataParameter parameter, DateOnly value)
    {
        parameter.DbType = DbType.Date;
        parameter.Value = value;
    }
}

internal sealed class UtcTimestampHandler : SqlMapper.TypeHandler<DateTimeOffset>
{
    public override DateTimeOffset Parse(object value) => value is DateTimeOffset timestamp
        ? timestamp : new DateTimeOffset(DateTime.SpecifyKind((DateTime)value, DateTimeKind.Utc));
    public override void SetValue(IDbDataParameter parameter, DateTimeOffset value)
    {
        parameter.DbType = DbType.DateTimeOffset;
        parameter.Value = value.ToUniversalTime();
    }
}
