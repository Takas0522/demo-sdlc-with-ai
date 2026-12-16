using Dapper;
using Microsoft.Data.Sqlite;

namespace Saas.Api;

public static partial class SalesEndpoints
{
    private static async Task<IResult> ActivateLine(Db database, Guid id, HttpContext ctx, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await database.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            var target = await db.QuerySingleOrDefaultAsync<ActivationTarget>(
                """
                select o.id as order_id, o.tenant_id, o.state as order_state
                from sales_order_lines l join sales_orders o on o.id = l.order_id where l.id = @Id
                """, new { Id = id }, tx) ?? throw Rule.Missing("order_line_not_found", "受注明細が見つかりません。");
            if (target.TenantId is not { } tenantId)
                throw target.OrderState == "Confirmed"
                    ? Rule.Conflict("tenant_required", "受注にテナントを紐付けてください。")
                    : Rule.Conflict("order_not_confirmed", "確定済みの受注明細のみ有効化できます。");

            await Db.RequireTenant(db, tx, tenantId);
            var now = clock.GetUtcNow();
            var existing = await db.QuerySingleOrDefaultAsync<Subscription>(
                SubscriptionSql + "where s.order_line_id = @Id and s.tenant_id = @TenantId",
                new { Id = id, TenantId = tenantId, Now = now }, tx);
            if (existing is not null)
                return Results.Ok(existing);

            var order = await LockOrder(db, tx, target.OrderId);
            var line = await db.QuerySingleAsync<ActivationLine>(ActivationLineSql + "where l.id = @Id",
                new { Id = id, Now = now, Month = Clock.Month(now) }, tx);
            var reasons = BlockingReasons(order, line, now);
            if (reasons.Length > 0)
                throw Rule.Conflict(reasons[0].Code, reasons[0].Message);

            var subscriptionId = Guid.NewGuid();
            try
            {
                await db.ExecuteAsync(
                    """
                    insert into subscriptions (id, tenant_id, order_line_id, service_id, started_at)
                    values (@SubscriptionId, @TenantId, @Id, @ServiceId, @Now)
                    """, new { SubscriptionId = subscriptionId, TenantId = tenantId, Id = id, line.ServiceId, Now = now }, tx);
            }
            catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 1811 &&
                                             ex.Message.Contains("subscription_overlap", StringComparison.Ordinal))
            {
                throw Rule.Conflict("subscription_overlap", "同じサービスの有効期間と重複する契約があります。");
            }
            await db.ExecuteAsync(
                """
                insert into subscription_price_assignments (subscription_id, price_plan_version_id, starts_at)
                values (@SubscriptionId, @PricePlanVersionId, @Now)
                """, new { SubscriptionId = subscriptionId, line.PricePlanVersionId, Now = now }, tx);

            var complete = await db.ExecuteScalarAsync<bool>(
                """
                select not exists(select 1 from sales_order_lines l
                    where l.order_id = @OrderId and not exists(select 1 from subscriptions s where s.order_line_id = l.id))
                """, new { target.OrderId }, tx);
            var updated = await SetOrderState(db, tx, order.Id, complete ? "Fulfilled" : "Confirmed");
            var subscription = await db.QuerySingleAsync<Subscription>(
                SubscriptionSql + "where s.id = @SubscriptionId", new { SubscriptionId = subscriptionId, Now = now }, tx);
            await Db.Audit(db, tx, ctx, "order_line.activate", "Subscription", subscriptionId, null,
                new { subscription, line.PricePlanVersionId }, now);
            if (complete)
                await Db.Audit(db, tx, ctx, "order.fulfill", "SalesOrder", order.Id, order, updated, now);
            return Results.Ok(subscription);
        });
    }

    private static async Task<object> OrderDetail(SqliteConnection db, Order order, DateTimeOffset now, SqliteTransaction tx)
    {
        var summary = order as OrderSummary ?? await db.QuerySingleAsync<OrderSummary>(
            OrderSummarySql + "where o.id = @Id", new { order.Id }, tx);
        var lines = await db.QueryAsync<ActivationLine>(
            ActivationLineSql + "where l.order_id = @Id order by svc.code, l.id",
            new { order.Id, Now = now, Month = Clock.Month(now) }, tx);
        return new
        {
            order.Id, order.CustomerId, summary.CustomerName,
            order.TenantId, summary.TenantName, summary.TenantState, order.Number,
            order.State, order.Version, summary.LineCount, summary.ActivatedLineCount,
            lines = lines.Select(line => new
            {
                line.Id, line.ServiceId, line.ServiceCode, line.ServiceName,
                line.PricePlanVersionId, line.PricePlanName, line.PricePlanVersion,
                line.DesiredStart, line.SubscriptionId,
                blockingReasons = BlockingReasons(order, line, now)
            }).ToArray()
        };
    }

    private static ActivationBlock[] BlockingReasons(Order order, ActivationLine line, DateTimeOffset now)
    {
        if (line.SubscriptionId is not null)
            return [];
        if (order.State != "Confirmed")
            return [new("order_not_confirmed", "確定済みの受注明細のみ有効化できます。")];

        var reasons = new List<ActivationBlock>();
        if (order.TenantId is null)
            reasons.Add(new("tenant_required", "受注にテナントを紐付けてください。"));
        else
        {
            if (line.TenantState == "Suspended")
                reasons.Add(new("tenant_suspended", "停止中のテナントを再開してください。"));
            else if (line.TenantState != "Active")
                reasons.Add(new("tenant_not_activated", "テナントをアクティベーションしてください。"));
            if (!line.HasAdministrator && line.TenantState is "Active" or "Suspended")
                reasons.Add(new("administrator_required", "有効なテナント管理者を設定してください。"));
        }

        if (line.DesiredStart > TokyoDate(now))
            reasons.Add(new("desired_start_in_future", "希望開始日以降に有効化してください。"));
        if (!line.PlanAvailable)
            reasons.Add(new("activation_plan_unavailable", "開始月に選択した公開済み料金プラン版を適用できません。"));
        if (line.HasOverlap)
            reasons.Add(new("subscription_overlap", "同じサービスの有効期間と重複する契約があります。"));
        if (line.MonthClosed)
            reasons.Add(new("billing_month_closed", "開始月の請求は確定済みです。"));
        return reasons.ToArray();
    }

    private const string ActivationLineSql = """
        select l.id, l.service_id, svc.code as service_code, svc.name as service_name,
          l.price_plan_version_id, p.name as price_plan_name, p.version as price_plan_version,
          l.desired_start, s.id as subscription_id, t.state as tenant_state,
          exists(select 1 from tenant_administrators a where a.tenant_id = t.id and a.active) as has_administrator,
          (p.state = 'Published' and p.service_id = l.service_id and p.available_month <= @Month) as plan_available,
          exists(select 1 from subscriptions other where other.tenant_id = t.id and other.service_id = l.service_id
            and (other.ends_at is null or other.ends_at > @Now)) as has_overlap,
          exists(select 1 from billing_periods b where b.tenant_id = t.id and b.month = @Month
            and b.state = 'Closed') as month_closed
        from sales_order_lines l join sales_orders o on o.id = l.order_id
        join services svc on svc.id = l.service_id join price_plan_versions p on p.id = l.price_plan_version_id
        left join tenants t on t.id = o.tenant_id left join subscriptions s on s.order_line_id = l.id

        """;

    private const string SubscriptionSql = """
        select s.*, svc.code as service_code, svc.name as service_name,
          case when s.ends_at <= @Now then 'Ended' else 'Active' end as state
        from subscriptions s join services svc on svc.id = s.service_id

        """;

    private sealed record ActivationBlock(string Code, string Message);

    private sealed class ActivationTarget
    {
        public Guid OrderId { get; init; }
        public Guid? TenantId { get; init; }
        public string OrderState { get; init; } = "";
    }

    private sealed class ActivationLine
    {
        public Guid Id { get; init; }
        public Guid ServiceId { get; init; }
        public string ServiceCode { get; init; } = "";
        public string ServiceName { get; init; } = "";
        public Guid PricePlanVersionId { get; init; }
        public string PricePlanName { get; init; } = "";
        public int PricePlanVersion { get; init; }
        public DateOnly DesiredStart { get; init; }
        public Guid? SubscriptionId { get; init; }
        public string? TenantState { get; init; }
        public bool HasAdministrator { get; init; }
        public bool PlanAvailable { get; init; }
        public bool HasOverlap { get; init; }
        public bool MonthClosed { get; init; }
    }

    private sealed class Subscription
    {
        public Guid Id { get; init; }
        public Guid TenantId { get; init; }
        public Guid OrderLineId { get; init; }
        public Guid ServiceId { get; init; }
        public string ServiceCode { get; init; } = "";
        public string ServiceName { get; init; } = "";
        public DateTimeOffset StartedAt { get; init; }
        public DateTimeOffset? EndsAt { get; init; }
        public long Version { get; init; }
        public string State { get; init; } = "";
    }
}
