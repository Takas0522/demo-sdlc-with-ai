using Dapper;
using Microsoft.Data.Sqlite;

namespace Saas.Api;

public static partial class SalesEndpoints
{
    public static void MapSales(this RouteGroupBuilder api)
    {
        api.MapGet("/dashboard", Dashboard);
        api.MapGet("/customers", ListCustomers);
        api.MapGet("/customers/{id:guid}", GetCustomer);
        api.MapPost("/customers", CreateCustomer).RequireAuthorization("Sales");
        api.MapPatch("/customers/{id:guid}", UpdateCustomer).RequireAuthorization("Sales");

        api.MapGet("/orders", ListOrders);
        api.MapGet("/orders/{id:guid}", GetOrder);
        api.MapPost("/orders", CreateOrder).RequireAuthorization("Sales");
        api.MapPost("/orders/{id:guid}/confirm", ConfirmOrder).RequireAuthorization("Sales");
        api.MapPost("/orders/{id:guid}/cancel", CancelOrder).RequireAuthorization("Sales");
        api.MapPost("/orders/{id:guid}/tenant", AttachTenant).RequireAuthorization("Operations");
        api.MapPost("/order-lines/{id:guid}/activate", ActivateLine).RequireAuthorization("Operations");

        api.MapGet("/tenants", ListTenants);
        api.MapGet("/tenants/{id:guid}", GetTenant);
        api.MapPost("/tenants", CreateTenant).RequireAuthorization("Operations");
        api.MapPost("/tenants/{id:guid}/activate", ActivateTenant).RequireAuthorization("Operations");
        api.MapPost("/tenants/{id:guid}/suspend", SuspendTenant).RequireAuthorization("Operations");
        api.MapPost("/tenants/{id:guid}/resume", ResumeTenant).RequireAuthorization("Operations");
        api.MapPost("/tenants/{id:guid}/administrators", AddAdministrator).RequireAuthorization("Operations");
        api.MapPost("/tenants/{id:guid}/administrators/{adminId:guid}/deactivate", DeactivateAdministrator)
            .RequireAuthorization("Operations");
    }

    private static async Task<IResult> ListCustomers(Db database, int? page, int? pageSize, CancellationToken ct)
    {
        var (offset, limit) = Db.Paging(page, pageSize);
        await using var db = await database.Open(ct);
        return Results.Ok(await db.QueryAsync<Customer>(
            "select * from customers order by code, id limit @Limit offset @Offset", new { Limit = limit, Offset = offset }));
    }

    private static async Task<IResult> GetCustomer(Db database, Guid id, CancellationToken ct)
    {
        await using var db = await database.Open(ct);
        await using var tx = db.BeginTransaction(deferred: true);
        var customer = await FindCustomer(db, id, tx);
        var tenants = await db.QueryAsync<Tenant>(
            "select * from tenants where customer_id = @Id order by code, id", new { Id = id }, tx);
        var orders = await db.QueryAsync<Order>(
            "select * from sales_orders where customer_id = @Id order by number, id", new { Id = id }, tx);
        await tx.CommitAsync(ct);
        return Results.Ok(new { customer.Id, customer.Code, customer.Name, customer.Version, tenants, orders });
    }

    private static async Task<IResult> CreateCustomer(Db database, CustomerInput body, HttpContext ctx, TimeProvider clock, CancellationToken ct)
    {
        var code = Required(body.Code, "顧客コード");
        var name = Required(body.Name, "顧客名");
        var id = Guid.NewGuid();
        await using var db = await database.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            var customer = await db.QuerySingleOrDefaultAsync<Customer>(
                """
                insert into customers (id, code, name) values (@Id, @Code, @Name)
                on conflict (code) do nothing returning *
                """, new { Id = id, Code = code, Name = name }, tx)
                ?? throw Rule.Conflict("customer_code_exists", "この顧客コードは使用済みです。");
            await Db.Audit(db, tx, ctx, "customer.create", "Customer", id, null, customer, clock.GetUtcNow());
            return Results.Created($"/api/customers/{id}", customer);
        });
    }

    private static async Task<IResult> UpdateCustomer(Db database, Guid id, CustomerPatch body, HttpContext ctx, TimeProvider clock, CancellationToken ct)
    {
        if (body.Code is null && body.Name is null)
            throw Rule.Bad("missing_customer_fields", "更新する顧客情報を指定してください。");
        var code = body.Code is null ? null : Required(body.Code, "顧客コード");
        var name = body.Name is null ? null : Required(body.Name, "顧客名");
        await using var db = await database.Open(ct);
        try
        {
            return await Db.Tx(db, async tx =>
            {
                var before = await FindCustomer(db, id, tx);
                CheckVersion(body.Version, before.Version);
                var after = await db.QuerySingleAsync<Customer>(
                    """
                    update customers set code = coalesce(@Code, code), name = coalesce(@Name, name), version = version + 1
                    where id = @Id returning *
                    """, new { Id = id, Code = code, Name = name }, tx);
                await Db.Audit(db, tx, ctx, "customer.update", "Customer", id, before, after, clock.GetUtcNow());
                return Results.Ok(after);
            });
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067 &&
                                         ex.Message.Contains("customers.code", StringComparison.Ordinal))
        {
            throw Rule.Conflict("customer_code_exists", "この顧客コードは使用済みです。");
        }
    }

    private static async Task<IResult> ListOrders(Db database, Guid? customerId, string? state, int? page, int? pageSize, CancellationToken ct)
    {
        var (offset, limit) = Db.Paging(page, pageSize);
        if (state is not (null or "Draft" or "Confirmed" or "Cancelled" or "Fulfilled"))
            throw Rule.Bad("invalid_order_state", "受注の状態が正しくありません。");
        await using var db = await database.Open(ct);
        return Results.Ok(await db.QueryAsync<OrderSummary>(
            OrderSummarySql + """
                where (@CustomerId is null or o.customer_id = @CustomerId)
                  and (@State is null or o.state = @State)
                order by o.number, o.id limit @Limit offset @Offset
                """, new { CustomerId = customerId, State = state, Limit = limit, Offset = offset }));
    }

    private static async Task<IResult> GetOrder(Db database, Guid id, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await database.Open(ct);
        await using var tx = db.BeginTransaction(deferred: true);
        var order = await db.QuerySingleOrDefaultAsync<OrderSummary>(OrderSummarySql + "where o.id = @Id", new { Id = id }, tx)
            ?? throw Rule.Missing("order_not_found", "受注が見つかりません。");
        var detail = await OrderDetail(db, order, clock.GetUtcNow(), tx);
        await tx.CommitAsync(ct);
        return Results.Ok(detail);
    }

    private static async Task<IResult> CreateOrder(Db database, OrderInput body, HttpContext ctx, TimeProvider clock, CancellationToken ct)
    {
        var number = Required(body.Number, "受注番号");
        var customerId = RequiredId(body.CustomerId, "顧客");
        if (body.Lines is not { Length: > 0 } || body.Lines.Any(line => line is null))
            throw Rule.Bad("order_lines_required", "受注明細を1件以上指定してください。");
        var lines = body.Lines.Select(line =>
        {
            var item = line!;
            if (item.DesiredStart is not { Year: > 1 and < 9999 } start)
                throw Rule.Bad("invalid_desired_start", "希望開始日を有効な日付で指定してください。");
            return new
            {
                id = Guid.NewGuid(),
                serviceId = RequiredId(item.ServiceId, "サービス"),
                pricePlanVersionId = RequiredId(item.PricePlanVersionId, "料金プラン版"),
                desiredStart = start
            };
        }).ToArray();
        if (lines.Select(line => line.serviceId).Distinct().Count() != lines.Length)
            throw Rule.Bad("duplicate_order_service", "同じサービスを重複して選択できません。");

        var id = Guid.NewGuid();
        var tenantId = body.TenantId;
        await using var db = await database.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            await FindCustomer(db, customerId, tx);
            if (tenantId is { } target)
                CheckCustomer((await FindTenant(db, target, tx)).CustomerId, customerId);
            var order = await db.QuerySingleOrDefaultAsync<Order>(
                """
                insert into sales_orders (id, customer_id, tenant_id, number, state)
                values (@Id, @CustomerId, @TenantId, @Number, 'Draft')
                on conflict (number) do nothing returning *
                """, new { Id = id, CustomerId = customerId, TenantId = tenantId, Number = number }, tx)
                ?? throw Rule.Conflict("order_number_exists", "この受注番号は使用済みです。");

            foreach (var line in lines)
            {
                await ValidatePlan(db, tx, line.serviceId, line.pricePlanVersionId, line.desiredStart);
                await db.ExecuteAsync(
                    """
                    insert into sales_order_lines (id, order_id, service_id, price_plan_version_id, desired_start)
                    values (@Id, @OrderId, @ServiceId, @PricePlanVersionId, @DesiredStart)
                    """, new { Id = line.id, OrderId = id, ServiceId = line.serviceId, PricePlanVersionId = line.pricePlanVersionId, DesiredStart = line.desiredStart }, tx);
            }
            var now = clock.GetUtcNow();
            await Db.Audit(db, tx, ctx, "order.create", "SalesOrder", id, null, new { order, lines }, now);
            return Results.Created($"/api/orders/{id}", await OrderDetail(db, order, now, tx));
        });
    }

    private static async Task<IResult> ConfirmOrder(Db database, Guid id, VersionInput body, HttpContext ctx, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await database.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            var order = await LockOrder(db, tx, id);
            CheckVersion(body.Version, order.Version);
            if (order.State != "Draft")
                throw Rule.Conflict("order_not_draft", "下書きの受注のみ確定できます。");
            var lines = (await db.QueryAsync<LinePlan>(
                """
                select service_id, price_plan_version_id, desired_start
                from sales_order_lines where order_id = @Id
                """, new { Id = id }, tx)).AsList();
            if (lines.Count == 0)
                throw Rule.Conflict("order_lines_required", "確定するには受注明細が必要です。");
            foreach (var line in lines)
                await ValidatePlan(db, tx, line.ServiceId, line.PricePlanVersionId, line.DesiredStart);
            var updated = await SetOrderState(db, tx, id, "Confirmed");
            var now = clock.GetUtcNow();
            await Db.Audit(db, tx, ctx, "order.confirm", "SalesOrder", id, order, updated, now);
            return Results.Ok(await OrderDetail(db, updated, now, tx));
        });
    }

    private static async Task<IResult> CancelOrder(Db database, Guid id, CancellationInput body, HttpContext ctx, TimeProvider clock, CancellationToken ct)
    {
        var reason = Required(body.Reason, "取消理由");
        await using var db = await database.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            var order = await LockOrder(db, tx, id);
            CheckVersion(body.Version, order.Version);
            if (order.State is not ("Draft" or "Confirmed"))
                throw Rule.Conflict("order_not_cancellable", "この状態の受注は取り消せません。");
            if (await db.ExecuteScalarAsync<bool>(
                """
                select exists(select 1 from sales_order_lines l join subscriptions s on s.order_line_id = l.id
                              where l.order_id = @Id)
                """, new { Id = id }, tx))
                throw Rule.Conflict("order_has_subscriptions", "サービスを有効化した受注は取り消せません。");
            var updated = await SetOrderState(db, tx, id, "Cancelled");
            var now = clock.GetUtcNow();
            await Db.Audit(db, tx, ctx, "order.cancel", "SalesOrder", id, order, new { order = updated, reason }, now);
            return Results.Ok(await OrderDetail(db, updated, now, tx));
        });
    }

    private static async Task<IResult> AttachTenant(Db database, Guid id, TenantInput body, HttpContext ctx, TimeProvider clock, CancellationToken ct)
    {
        var tenantId = RequiredId(body.TenantId, "テナント");
        await using var db = await database.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            await Db.RequireTenant(db, tx, tenantId);
            var tenant = await FindTenant(db, tenantId, tx);
            var order = await LockOrder(db, tx, id);
            CheckVersion(body.Version, order.Version);
            if (order.State != "Confirmed" || order.TenantId is not null)
                throw Rule.Conflict("order_tenant_not_attachable", "テナント未指定の確定受注にのみ紐付けできます。");
            CheckCustomer(tenant.CustomerId, order.CustomerId);
            var updated = await db.QuerySingleAsync<Order>(
                "update sales_orders set tenant_id = @TenantId, version = version + 1 where id = @Id returning *",
                new { Id = id, TenantId = tenantId }, tx);
            var now = clock.GetUtcNow();
            await Db.Audit(db, tx, ctx, "order.attach_tenant", "SalesOrder", id, order, updated, now);
            return Results.Ok(await OrderDetail(db, updated, now, tx));
        });
    }

    private static async Task<IResult> Dashboard(Db database, int? page, int? pageSize, TimeProvider clock, CancellationToken ct)
    {
        var (offset, limit) = Db.Paging(page, pageSize);
        var now = clock.GetUtcNow();
        await using var db = await database.Open(ct);
        await using var tx = db.BeginTransaction(deferred: true);
        var counts = await db.QuerySingleAsync<DashboardCounts>(
            """
            select count(*) as pending_orders,
              count(*) filter (where t.id is null or t.state = 'Provisioned') as unprovisioned,
              count(*) filter (where t.state in ('Active', 'Suspended') and a.tenant_id is null) as missing_administrators,
              count(*) filter (where t.state = 'Active' and a.tenant_id is not null and exists (
                  select 1 from sales_order_lines l
                  join price_plan_versions p on p.id = l.price_plan_version_id
                  where l.order_id = o.id and l.desired_start <= @Today
                    and p.state = 'Published' and p.service_id = l.service_id
                    and p.available_month <= @Month
                    and not exists (select 1 from subscriptions s where s.order_line_id = l.id
                        or (s.tenant_id = t.id and s.service_id = l.service_id and (s.ends_at is null or s.ends_at > @Now)))
                    and not exists (select 1 from billing_periods b where b.tenant_id = t.id
                        and b.month = @Month and b.state = 'Closed')
              )) as awaiting_activation
            from sales_orders o
            left join tenants t on t.id = o.tenant_id
            left join (select distinct tenant_id from tenant_administrators where active) a on a.tenant_id = t.id
            where o.state = 'Confirmed'
            """, new { Today = TokyoDate(now), Month = Clock.Month(now), Now = now }, tx);
        var orders = await db.QueryAsync<OrderSummary>(
            OrderSummarySql + "where o.state = 'Confirmed' order by o.number, o.id limit @Limit offset @Offset",
            new { Limit = limit, Offset = offset }, tx);
        await tx.CommitAsync(ct);
        return Results.Ok(new { counts.PendingOrders, counts.Unprovisioned, counts.MissingAdministrators, counts.AwaitingActivation, orders });
    }

    private const string OrderSummarySql = """
        select o.*, c.name as customer_name, t.name as tenant_name, t.state as tenant_state,
          (select count(*) from sales_order_lines l where l.order_id = o.id) as line_count,
          (select count(*) from sales_order_lines l join subscriptions s on s.order_line_id = l.id
            where l.order_id = o.id) as activated_line_count
        from sales_orders o join customers c on c.id = o.customer_id
        left join tenants t on t.id = o.tenant_id

        """;

    private static async Task<Customer> FindCustomer(SqliteConnection db, Guid id, SqliteTransaction tx)
        => await db.QuerySingleOrDefaultAsync<Customer>(
            "select * from customers where id = @Id",
            new { Id = id }, tx) ?? throw Rule.Missing("customer_not_found", "顧客が見つかりません。");

    private static async Task<Order> LockOrder(SqliteConnection db, SqliteTransaction tx, Guid id)
        => await db.QuerySingleOrDefaultAsync<Order>("select * from sales_orders where id = @Id", new { Id = id }, tx)
            ?? throw Rule.Missing("order_not_found", "受注が見つかりません。");

    private static Task<Order> SetOrderState(SqliteConnection db, SqliteTransaction tx, Guid id, string state)
        => db.QuerySingleAsync<Order>(
            "update sales_orders set state = @State, version = version + 1 where id = @Id returning *", new { Id = id, State = state }, tx);

    private static async Task ValidatePlan(SqliteConnection db, SqliteTransaction tx, Guid serviceId, Guid pricePlanVersionId, DateOnly desiredStart)
    {
        var desiredMonth = new DateOnly(desiredStart.Year, desiredStart.Month, 1);
        if (!await db.ExecuteScalarAsync<bool>(
            """
            select exists(select 1 from price_plan_versions p join services s on s.id = p.service_id
                where p.id = @PricePlanVersionId and s.id = @ServiceId and s.offered and p.state = 'Published'
                  and p.available_month <= @DesiredMonth)
            """, new { ServiceId = serviceId, PricePlanVersionId = pricePlanVersionId, DesiredMonth = desiredMonth }, tx))
            throw Rule.Bad("order_plan_unavailable", "提供中のサービスについて希望開始月に選択できる公開済み料金プラン版を指定してください。");
    }

    private static void CheckCustomer(Guid tenantCustomerId, Guid orderCustomerId)
    {
        if (tenantCustomerId != orderCustomerId)
            throw Rule.Conflict("tenant_customer_mismatch", "受注と同じ顧客のテナントを指定してください。");
    }

    private static void CheckVersion(long? expected, long actual)
    {
        if (expected is null or < 1)
            throw Rule.Bad("version_required", "更新版を指定してください。");
        if (expected != actual)
            throw Rule.Conflict("version_conflict", "他の操作で更新されました。再読込してください。");
    }

    private static string Required(string? value, string label)
        => string.IsNullOrWhiteSpace(value)
            ? throw Rule.Bad("required_field", $"{label}を指定してください。")
            : value.Trim();

    private static Guid RequiredId(Guid? id, string label)
        => id is { } value && value != Guid.Empty ? value
            : throw Rule.Bad("required_field", $"{label}を指定してください。");

    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
    private static DateOnly TokyoDate(DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Tokyo).DateTime);

    public sealed record CustomerInput(string? Code, string? Name);
    public sealed record CustomerPatch(string? Code, string? Name, long? Version);
    public sealed record OrderInput(string? Number, Guid? CustomerId, Guid? TenantId, OrderLineInput?[]? Lines);
    public sealed record OrderLineInput(Guid? ServiceId, Guid? PricePlanVersionId, DateOnly? DesiredStart);
    public sealed record VersionInput(long? Version);
    public sealed record CancellationInput(long? Version, string? Reason);
    public sealed record TenantInput(long? Version, Guid? TenantId);

    private sealed class Customer
    {
        public Guid Id { get; init; }
        public string Code { get; init; } = "";
        public string Name { get; init; } = "";
        public long Version { get; init; }
    }

    private class Order
    {
        public Guid Id { get; init; }
        public Guid CustomerId { get; init; }
        public Guid? TenantId { get; init; }
        public string Number { get; init; } = "";
        public string State { get; init; } = "";
        public long Version { get; init; }
    }

    private sealed class OrderSummary : Order
    {
        public string CustomerName { get; init; } = "";
        public string? TenantName { get; init; }
        public string? TenantState { get; init; }
        public long LineCount { get; init; }
        public long ActivatedLineCount { get; init; }
    }

    private sealed class LinePlan
    {
        public Guid ServiceId { get; init; }
        public Guid PricePlanVersionId { get; init; }
        public DateOnly DesiredStart { get; init; }
    }

    private sealed class DashboardCounts
    {
        public long PendingOrders { get; init; }
        public long Unprovisioned { get; init; }
        public long MissingAdministrators { get; init; }
        public long AwaitingActivation { get; init; }
    }
}
