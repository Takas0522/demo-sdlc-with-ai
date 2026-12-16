using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Saas.Api;

public static partial class BillingEndpoints
{
    private const string Open = "Open";
    private const string Closed = "Closed";
    private const string Workflow = "workflow_execution";
    private const string ActiveUser = "active_user";
    private const string ProcessedPage = "processed_page";
    private const string TaxRate = "0.10";

    public static void MapBilling(this RouteGroupBuilder api, bool development)
    {
        if (development)
            api.MapPost("/dev/usage-batches", GenerateUsage).RequireAuthorization("Operations");

        api.MapGet("/tenants/{id:guid}/usage", GetUsage);
        api.MapGet("/tenants/{id:guid}/billing-preview", Preview);
        api.MapPost("/tenants/{id:guid}/billing-periods/{month}/close", Close).RequireAuthorization("Operations");
        api.MapGet("/tenants/{id:guid}/invoices", ListInvoices);
        api.MapGet("/invoices/{id:guid}", GetInvoice);
    }

    private static async Task<IResult> GetUsage(
        Guid id, string? month, Db store, CancellationToken ct) =>
        await ReadMonth(id, month, store, ct, async (db, tx, period, state) =>
        {
            var lines = (await ReadMonthlyRows(db, tx, id, period)).Select(UsageLine).ToArray();
            return Results.Ok(new { tenantId = id, month = Clock.Format(period), state, lines });
        });

    private static async Task<IResult> Preview(
        Guid id, string? month, Db store, TimeProvider clock, CancellationToken ct) =>
        await ReadMonth(id, month, store, ct, async (db, tx, period, state) =>
        {
            var calculation = await CalculateMonth(db, tx, id, period);
            return Results.Ok(new
            {
                tenantId = id,
                month = Clock.Format(period),
                state,
                canClose = state == Open && period < Clock.Month(clock.GetUtcNow()),
                calculation.Subtotal,
                calculation.Tax,
                calculation.Total,
                taxRate = TaxRate,
                calculation.Lines
            });
        });

    private static async Task<IResult> ReadMonth(Guid tenantId, string? month, Db store, CancellationToken ct,
        Func<SqliteConnection, SqliteTransaction, DateOnly, string, Task<IResult>> work)
    {
        var period = Clock.ParseMonth(month);
        await using var db = await store.Open(ct);
        return await BillingResult(() => Db.Tx(db, async tx =>
        {
            await Db.RequireTenant(db, tx, tenantId);
            var state = await PeriodState(db, tx, tenantId, period);
            return await work(db, tx, period, state);
        }, readOnly: true));
    }

    private static async Task<IResult> Close(
        Guid id, string month, Db store, TimeProvider clock, HttpContext ctx, CancellationToken ct)
    {
        var period = Clock.ParseMonth(month);
        await using var db = await store.Open(ct);
        return await BillingResult(() => Db.Tx(db, tx =>
            ClosePeriod(db, tx, id, period, clock, ctx.User.Identity?.Name ?? "demo", ctx.TraceIdentifier)));
    }

    internal static async Task<IResult> ClosePeriod(SqliteConnection db, SqliteTransaction tx,
        Guid tenantId, DateOnly period, TimeProvider clock, string actor, string correlationId)
    {
        await Db.RequireTenant(db, tx, tenantId);

        var args = new { TenantId = tenantId, Period = period };
        var state = await PeriodState(db, tx, tenantId, period);
        if (state == Closed)
        {
            var existing = await db.QuerySingleOrDefaultAsync<InvoiceHeader>(InvoiceHeaderSql +
                " where tenant_id = @TenantId and month = @Period", args, tx)
                ?? throw Rule.Conflict("invoice_missing", "締め済み月の請求が見つかりません。");
            return await InvoiceResult(db, existing, tx);
        }

        var now = clock.GetUtcNow();
        if (period >= Clock.Month(now))
            throw Rule.Conflict("month_not_ended", "終了済みの請求月のみ締めることができます。");

        var calculation = await CalculateMonth(db, tx, tenantId, period);
        var invoiceId = Guid.NewGuid();
        await db.ExecuteAsync("""
            insert into billing_periods (tenant_id, month, state)
            values (@TenantId, @Period, 'Open')
            on conflict (tenant_id, month) do nothing
            """, args, tx);
        var invoice = await db.QuerySingleAsync<InvoiceHeader>("""
            insert into invoices (id, tenant_id, month, subtotal, tax, total, closed_at)
            values (@Id, @TenantId, @Period, @Subtotal, @Tax, @Total, @ClosedAt)
            returning id, tenant_id as TenantId, substr(month, 1, 7) as Month,
                      subtotal, tax, total, tax_rate as TaxRate, closed_at as ClosedAt
            """, new
        {
            Id = invoiceId,
            TenantId = tenantId,
            Period = period,
            calculation.Subtotal,
            calculation.Tax,
            calculation.Total,
            ClosedAt = now.ToUniversalTime()
        }, tx);

        await db.ExecuteAsync("""
            insert into invoice_lines (id, invoice_id, subscription_id, price_plan_version_id, snapshot)
            values (@Id, @InvoiceId, @SubscriptionId, @PricePlanVersionId, @Snapshot)
            """, calculation.Lines.Select(line => new
            {
                Id = Guid.NewGuid(),
                InvoiceId = invoiceId,
                line.SubscriptionId,
                line.PricePlanVersionId,
                Snapshot = Db.Json(line)
            }), tx);

        await db.ExecuteAsync("""
            update billing_periods set state = 'Closed'
            where tenant_id = @TenantId and month = @Period
            """, args, tx);
        await Db.Audit(db, tx, actor, correlationId, "CloseBillingPeriod", "Invoice", invoiceId,
            new { state = Open }, new { state = Closed, invoice }, now);
        return FinalizedInvoice(invoice, calculation.Lines);
    }

    private static async Task<IResult> ListInvoices(
        Guid id, int? page, int? pageSize, Db store, CancellationToken ct)
    {
        var (skip, take) = Db.Paging(page, pageSize);
        await using var db = await store.Open(ct);
        if (!await db.ExecuteScalarAsync<bool>("select exists (select 1 from tenants where id = @Id)", new { Id = id }))
            throw Rule.Missing("tenant_not_found", "テナントが見つかりません。");
        var invoices = await db.QueryAsync<InvoiceHeader>(InvoiceHeaderSql +
            " where tenant_id = @Id order by month desc, id limit @Take offset @Skip", new { Id = id, Take = take, Skip = skip });
        return Results.Ok(invoices);
    }

    private static async Task<IResult> GetInvoice(Guid id, Db store, CancellationToken ct)
    {
        await using var db = await store.Open(ct);
        var invoice = await db.QuerySingleOrDefaultAsync<InvoiceHeader>(InvoiceHeaderSql + " where id = @Id", new { Id = id })
            ?? throw Rule.Missing("invoice_not_found", "請求が見つかりません。");
        return await InvoiceResult(db, invoice, null);
    }

    private static async Task<IResult> InvoiceResult(SqliteConnection db, InvoiceHeader invoice, SqliteTransaction? tx)
    {
        var snapshots = await db.QueryAsync<string>("""
            select snapshot from invoice_lines where invoice_id = @Id
            order by snapshot ->> 'serviceCode', subscription_id
            """, new { invoice.Id }, tx);
        return FinalizedInvoice(invoice, snapshots.Select(Db.ReadJson).ToArray());
    }

    private static IResult FinalizedInvoice(InvoiceHeader invoice, object lines) => Results.Ok(new
    {
        invoice.Id,
        invoice.TenantId,
        invoice.Month,
        state = Closed,
        canClose = false,
        invoice.Subtotal,
        invoice.Tax,
        invoice.Total,
        invoice.TaxRate,
        invoice.ClosedAt,
        lines
    });

    private static async Task<MonthCalculation> CalculateMonth(SqliteConnection db, SqliteTransaction tx, Guid tenantId, DateOnly period)
    {
        var rows = await ReadMonthlyRows(db, tx, tenantId, period);
        List<InvoiceLine> lines = [];
        foreach (var row in rows)
        {
            if (row.AssignmentCount != 1 || !row.PriceCoversPeriod || row.PricePlanVersionId is not Guid planId ||
                row.Definition is null || row.PricePlanVersion is not int version ||
                row.PricePlanName is null || row.UnitLabel is null)
                throw new BillingConfigurationException();

            try
            {
                var price = Db.FromJson<PriceDefinition>(row.Definition);
                PricingMethod? expectedKind = row.Metric switch
                {
                    null => PricingMethod.Fixed,
                    Workflow => PricingMethod.Tiered,
                    ActiveUser => PricingMethod.UniqueUser,
                    ProcessedPage => PricingMethod.Block,
                    _ => null
                };
                if (price is null || price.Method != expectedKind)
                    throw new BillingConfigurationException();

                var charge = BillingCalculator.Calculate(price, row.Quantity);
                lines.Add(new InvoiceLine(row.SubscriptionId, row.ServiceId, row.ServiceCode, row.ServiceName,
                    row.Metric, row.EventCount, row.Quantity, planId, version, row.PricePlanName,
                    row.UnitLabel, price.Method.ToString(), Money(price.BaseAmount), Money(price.UnitPrice),
                    price.BlockSize, charge.BlockCount, charge.Tiers.Select(tier =>
                        new InvoiceTier(tier.UpTo, Money(tier.UnitPrice), tier.Quantity, Money(tier.Amount))).ToArray(),
                    charge.AmountYen, TaxRate));
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                throw new BillingConfigurationException(ex);
            }
        }

        var totals = BillingCalculator.CalculateTotals(lines.Select(line => line.Amount));
        return new(totals.SubtotalYen, totals.TaxYen, totals.TotalYen, lines.ToArray());
    }

    private static Task<IEnumerable<MonthlyRow>> ReadMonthlyRows(
        SqliteConnection db, SqliteTransaction tx, Guid tenantId, DateOnly period)
    {
        var from = Clock.Start(period);
        var to = Clock.Start(period.AddMonths(1));
        return db.QueryAsync<MonthlyRow>("""
            with monthly as (
                select id, service_id, max(started_at, @From) as starts, min(coalesce(ends_at, @To), @To) as ends
                from subscriptions
                where tenant_id = @TenantId and started_at < @To and (ends_at is null or ends_at > @From)
            ), assignments as (
                select sub.id, pa.price_plan_version_id,
                       count(*) over (partition by sub.id) as AssignmentCount,
                       row_number() over (partition by sub.id order by pa.starts_at) as rank,
                       pa.starts_at <= sub.starts and (pa.ends_at is null or pa.ends_at >= sub.ends) as PriceCoversPeriod
                from monthly sub join subscription_price_assignments pa on pa.subscription_id = sub.id
                where pa.starts_at < sub.ends and (pa.ends_at is null or pa.ends_at > sub.starts)
            ), usage as (
                select sub.id, count(e.id) as EventCount,
                       case when svc.metric = 'active_user' then count(distinct e.user_id)
                            else coalesce(sum(e.quantity), 0) end as Quantity
                from monthly sub join services svc on svc.id = sub.service_id
                left join usage_events e on e.subscription_id = sub.id and e.metric = svc.metric
                       and e.occurred_at >= sub.starts and e.occurred_at < sub.ends
                group by sub.id
            )
            select sub.id as SubscriptionId, svc.id as ServiceId, svc.code as ServiceCode,
                   svc.name as ServiceName, svc.metric, usage.EventCount, usage.Quantity,
                   plan.id as PricePlanVersionId, plan.version as PricePlanVersion,
                   plan.name as PricePlanName, plan.unit_label as UnitLabel,
                   plan.definition as Definition, coalesce(assignment.AssignmentCount, 0) as AssignmentCount,
                   coalesce(assignment.PriceCoversPeriod, false) as PriceCoversPeriod
            from monthly sub
            join services svc on svc.id = sub.service_id
            join usage on usage.id = sub.id
            left join assignments assignment on assignment.id = sub.id and assignment.rank = 1
            left join price_plan_versions plan on plan.id = assignment.price_plan_version_id
                                             and plan.service_id = svc.id and plan.state = 'Published'
            order by svc.code, sub.id
            """, new { TenantId = tenantId, From = from, To = to }, tx);
    }

    private static object UsageLine(MonthlyRow row) => new
    {
        row.SubscriptionId, row.ServiceId, row.ServiceCode, row.ServiceName, row.Metric, row.EventCount, row.Quantity
    };

    private static async Task<string> PeriodState(SqliteConnection db, SqliteTransaction tx, Guid tenantId, DateOnly period) =>
        await db.QuerySingleOrDefaultAsync<string>("""
            select state from billing_periods where tenant_id = @TenantId and month = @Period
            """, new { TenantId = tenantId, Period = period }, tx) ?? Open;

    private static async Task<IResult> BillingResult(Func<Task<IResult>> work)
    {
        try { return await work(); }
        catch (BillingConfigurationException)
        {
            throw Rule.Conflict("billing_configuration", "請求月の契約に有効な料金プラン版が設定されていません。");
        }
        catch (Exception ex) when (ex is OverflowException ||
            ex is SqliteException { SqliteErrorCode: 1 } sql && sql.Message.Contains("integer overflow", StringComparison.Ordinal))
        {
            throw Rule.Conflict("billing_overflow", "集計数量または請求金額が処理可能な範囲を超えています。");
        }
    }

    private static string Money(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private const string InvoiceHeaderSql = """
        select id, tenant_id as TenantId, substr(month, 1, 7) as Month, subtotal, tax, total,
               tax_rate as TaxRate, closed_at as ClosedAt
        from invoices
        """;

    private sealed class BillingConfigurationException(Exception? inner = null) : Exception("Invalid monthly billing configuration.", inner) { }

    private sealed record MonthCalculation(long Subtotal, long Tax, long Total, InvoiceLine[] Lines);
    private sealed record InvoiceLine(Guid SubscriptionId, Guid ServiceId, string ServiceCode, string ServiceName,
        string? Metric, long EventCount, long Quantity, Guid PricePlanVersionId, int PricePlanVersion, string PricePlanName,
        string UnitLabel, string Method, string BaseAmount, string UnitPrice, long? BlockSize, long? BlockCount,
        InvoiceTier[] Tiers, long Amount, string TaxRate);
    private sealed record InvoiceTier(long? UpTo, string UnitPrice, long Quantity, string Amount);

    private sealed record InvoiceHeader
    {
        public Guid Id { get; init; }
        public Guid TenantId { get; init; }
        public string Month { get; init; } = "";
        public long Subtotal { get; init; }
        public long Tax { get; init; }
        public long Total { get; init; }
        public string TaxRate { get; init; } = "";
        public DateTimeOffset ClosedAt { get; init; }
    }

    private sealed record MonthlyRow
    {
        public Guid SubscriptionId { get; init; }
        public Guid ServiceId { get; init; }
        public string ServiceCode { get; init; } = "";
        public string ServiceName { get; init; } = "";
        public string? Metric { get; init; }
        public long EventCount { get; init; }
        public long Quantity { get; init; }
        public Guid? PricePlanVersionId { get; init; }
        public int? PricePlanVersion { get; init; }
        public string? PricePlanName { get; init; }
        public string? UnitLabel { get; init; }
        public string? Definition { get; init; }
        public long AssignmentCount { get; init; }
        public bool PriceCoversPeriod { get; init; }
    }
}
