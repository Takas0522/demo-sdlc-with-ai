using System.Security.Claims;
using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Saas.Api;

DefaultTypeMap.MatchNamesWithUnderscores = true;
SqlMapper.RemoveTypeMap(typeof(Guid));
SqlMapper.RemoveTypeMap(typeof(Guid?));
SqlMapper.RemoveTypeMap(typeof(DateTimeOffset));
SqlMapper.RemoveTypeMap(typeof(DateTimeOffset?));
SqlMapper.AddTypeHandler(new GuidHandler());
SqlMapper.AddTypeHandler(new DateOnlyHandler());
SqlMapper.AddTypeHandler(new UtcTimestampHandler());

var builder = WebApplication.CreateBuilder(args);
if (!builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Demo:Enabled"))
    throw new InvalidOperationException("Demo authentication is available only in Development.");

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new Db(builder.Configuration.GetConnectionString("Saas") ??
    (builder.Environment.IsDevelopment() ? "Data Source=saas-demo.sqlite" : null)));
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<DemoTickets>();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "SaasDemo";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.ExpireTimeSpan = TimeSpan.FromHours(4);
    options.SlidingExpiration = false;
    options.Events.OnRedirectToLogin = ctx => Rule.Write(ctx.HttpContext, 401, "unauthenticated", "ログインが必要です。");
    options.Events.OnRedirectToAccessDenied = ctx => Rule.Write(ctx.HttpContext, 403, "forbidden", "この操作の権限がありません。");
});
builder.Services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
    .Configure<DemoTickets>((options, tickets) => options.SessionStore = tickets);
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("Sales", policy => policy.RequireRole("Sales", "Admin"))
    .AddPolicy("Operations", policy => policy.RequireRole("Operations", "Admin"))
    .AddPolicy("Admin", policy => policy.RequireRole("Admin"));
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.NumberHandling = JsonNumberHandling.AllowReadingFromString);
builder.Services.AddOpenApi();

var app = builder.Build();
var data = app.Services.GetRequiredService<Db>();
if (args is ["migrate"] or ["seed"])
{
    if (args[0] == "seed" && !app.Environment.IsDevelopment())
        throw new InvalidOperationException("Demo data may only be seeded in Development.");
    if (args[0] == "migrate") await data.Migrate();
    else await DemoSeed.Run(data);
    return;
}

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Correlation-ID"] = ctx.TraceIdentifier;
    try { await next(ctx); }
    catch (Rule error) when (!ctx.Response.HasStarted)
    {
        await Rule.Write(ctx, error.Status, error.Code, error.Message);
    }
    catch (BadHttpRequestException) when (!ctx.Response.HasStarted)
    {
        await Rule.Write(ctx, 400, "invalid_request", "入力形式が正しくありません。");
    }
    catch (SqliteException error) when (!ctx.Response.HasStarted && error.SqliteErrorCode is 5 or 6 or 19)
    {
        await Rule.Write(ctx, 409, "data_conflict", "状態または登録内容が競合しました。最新の内容を読み直してください。");
    }
    catch (Exception error) when (!ctx.Response.HasStarted && !ctx.RequestAborted.IsCancellationRequested)
    {
        app.Logger.LogError(error, "Request failed; correlation ID {CorrelationId}", ctx.TraceIdentifier);
        await Rule.Write(ctx, 500, "internal_error", "処理に失敗しました。相関IDを確認してください。");
    }
});
app.UseStatusCodePages(ctx => ctx.HttpContext.Response.StatusCode switch
{
    400 => Rule.Write(ctx.HttpContext, 400, "invalid_request", "入力形式が正しくありません。"),
    404 => Rule.Write(ctx.HttpContext, 404, "not_found", "対象が見つかりません。"),
    _ => Task.CompletedTask
});
app.UseAuthentication();
app.UseAuthorization();

var origin = builder.Configuration["Demo:Origin"] ?? "http://localhost:5173";
var loopback = app.Environment.IsDevelopment() && origin == "http://localhost:5173";
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") &&
        !(HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method) ||
          HttpMethods.IsOptions(ctx.Request.Method)))
    {
        var source = ctx.Request.Headers.Origin.ToString();
        if (source != origin && !(loopback && source == "http://127.0.0.1:5173"))
            throw Rule.Forbidden("invalid_origin", "許可された開発画面から操作してください。");
        if (!ctx.Request.Path.Equals("/api/dev/session", StringComparison.OrdinalIgnoreCase) &&
            (ctx.User.FindFirstValue("csrf") is not { } expected ||
             ctx.Request.Headers["X-CSRF-Token"].ToString() != expected))
            throw Rule.Forbidden("invalid_csrf", "セッションを読み直してから操作してください。");
    }
    await next(ctx);
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/health/ready", async (Db db, CancellationToken ct) =>
{
    await using var connection = await db.Open(ct);
    await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM schema_migrations");
    return Results.Ok(new { status = "ready" });
});
app.MapOpenApi();

var api = app.MapGroup("/api").RequireAuthorization();
api.MapGet("/session", (HttpContext ctx) => Results.Ok(Session(ctx.User))).AllowAnonymous();
if (app.Environment.IsDevelopment())
{
    api.MapPost("/dev/session", async (Login input, HttpContext ctx) =>
    {
        if (input.Role is not ("Sales" or "Operations" or "Admin"))
            throw Rule.Bad("invalid_role", "ロールを選択してください。");
        var csrf = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var identity = new ClaimsIdentity(
            [new(ClaimTypes.Name, $"demo:{input.Role}"), new(ClaimTypes.Role, input.Role), new("csrf", csrf)],
            CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        await ctx.SignInAsync(principal);
        return Results.Ok(Session(principal));
    }).AllowAnonymous();
}

api.MapSales();
api.MapCatalog();
api.MapBilling(app.Environment.IsDevelopment());
api.MapGet("/audit-logs", async (Db db, int? page, int? pageSize, string? correlationId, string? actor,
    string? startDate, string? endDate, CancellationToken ct) =>
{
    var (skip, take) = Db.Paging(page, pageSize);
    var start = AuditDate(startDate);
    var end = AuditDate(endDate);
    if (start > end)
        throw Rule.Bad("invalid_request", "終了日は開始日以降にしてください。");
    DateTimeOffset? from = start is { } first ? Clock.AuditDayStart(first) : null;
    DateTimeOffset? to = end is { } last
        ? last == DateOnly.MaxValue ? Clock.AuditDayStart(last).AddDays(1) : Clock.AuditDayStart(last.AddDays(1))
        : null;
    await using var connection = await db.Open(ct);
    var rows = await connection.QueryAsync<AuditRow>(new CommandDefinition("""
        SELECT id,actor,operation,entity,entity_id,occurred_at,before_data,after_data,correlation_id
        FROM audit_logs
        WHERE (@CorrelationId IS NULL OR correlation_id = @CorrelationId)
          AND (@Actor IS NULL OR actor = @Actor)
          AND (@From IS NULL OR occurred_at >= @From)
          AND (@To IS NULL OR occurred_at < @To)
        ORDER BY occurred_at DESC,id LIMIT @Take OFFSET @Skip
        """, new { CorrelationId = correlationId, Actor = actor, From = from, To = to, Take = take, Skip = skip },
        cancellationToken: ct));
    return Results.Ok(rows.Select(row => new
    {
        row.Id, row.Actor, row.Operation, row.Entity, row.EntityId, row.OccurredAt, row.CorrelationId,
        before = row.BeforeData is null ? (System.Text.Json.JsonElement?)null : Db.ReadJson(row.BeforeData),
        after = row.AfterData is null ? (System.Text.Json.JsonElement?)null : Db.ReadJson(row.AfterData)
    }));
}).RequireAuthorization("Admin");

app.Run();

static DateOnly? AuditDate(string? value) =>
    value is null ? null :
    DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
        ? date : throw Rule.Bad("invalid_request", "日付はYYYY-MM-DD形式で指定してください。");

static object Session(ClaimsPrincipal user) => new
{
    role = user.FindFirstValue(ClaimTypes.Role),
    csrfToken = user.FindFirstValue("csrf")
};

record Login(string Role);
record AuditRow
{
    public Guid Id { get; init; }
    public string Actor { get; init; } = "";
    public string Operation { get; init; } = "";
    public string Entity { get; init; } = "";
    public Guid EntityId { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public string? BeforeData { get; init; }
    public string? AfterData { get; init; }
    public string CorrelationId { get; init; } = "";
}
