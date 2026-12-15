using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;

namespace Saas.Api;

public static class CatalogEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string PlanColumns = """
        id, service_id AS ServiceId, version, state, available_month AS AvailableMonth,
        definition::text AS Definition, name, unit_label AS UnitLabel
        """;

    public static void MapCatalog(this RouteGroupBuilder api)
    {
        api.MapGet("/services", ListServices);
        api.MapPost("/services/{id:guid}/price-plan-versions", CreateVersion).RequireAuthorization("Admin");
        api.MapPost("/price-plan-versions/{id:guid}/publish", PublishVersion).RequireAuthorization("Admin");
        api.MapPost("/subscriptions/{id:guid}/price-changes", SchedulePriceChange).RequireAuthorization("Admin");
        api.MapPost("/subscriptions/{id:guid}/termination", ScheduleTermination).RequireAuthorization("Operations");
    }

    private static async Task<IResult> ListServices(Db store, CancellationToken ct)
    {
        await using var db = await store.Open(ct);
        using var rows = await db.QueryMultipleAsync(new CommandDefinition($"""
            SELECT id, code, name, metric, offered FROM services ORDER BY code, id;
            SELECT {PlanColumns} FROM price_plan_versions ORDER BY service_id, version;
            """, cancellationToken: ct));
        var services = await rows.ReadAsync<ServiceRow>();
        var versions = (await rows.ReadAsync<PlanRow>()).ToLookup(plan => plan.ServiceId, PlanView);
        return Results.Ok(services.Select(service => new
        {
            service.Id, service.Code, service.Name, service.Metric, service.Offered,
            pricePlanVersions = versions[service.Id].ToArray()
        }).ToArray());
    }

    private static async Task<IResult> CreateVersion(Guid id, CreatePlan request, Db store, HttpContext ctx, TimeProvider time, CancellationToken ct)
    {
        var month = Clock.ParseMonth(request.AvailableMonth);
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.UnitLabel))
            throw Rule.Bad("invalid_price_plan", "料金プラン名と単位ラベルを入力してください。");

        await using var db = await store.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            var service = await db.QuerySingleOrDefaultAsync<ServiceRow>(new CommandDefinition("""
                SELECT id, code, name, metric, offered FROM services WHERE id = @id FOR UPDATE
                """, new { id }, tx, cancellationToken: ct));
            if (service is null)
                throw Rule.Missing("service_not_found", "サービスが見つかりません。");

            var now = time.GetUtcNow();
            if (month <= Clock.Month(now))
                throw Rule.Bad("invalid_available_month", "料金プランの提供開始月は翌月以降にしてください。");
            if (ValidateDefinition(service.Metric, request.Definition) is { } problem)
                throw Rule.Bad("invalid_price_definition", problem);

            var row = await db.QuerySingleAsync<PlanRow>(new CommandDefinition($"""
                INSERT INTO price_plan_versions (id, service_id, version, state, available_month, definition, name, unit_label)
                VALUES (@planId, @id, (SELECT COALESCE(MAX(version), 0) + 1 FROM price_plan_versions WHERE service_id = @id),
                        'Draft', @month, CAST(@definition AS jsonb), @name, @unitLabel)
                RETURNING {PlanColumns}
                """, new
                {
                    planId = Guid.NewGuid(), id, month,
                    definition = StoreDefinition(request.Definition!),
                    name = request.Name.Trim(), unitLabel = request.UnitLabel.Trim()
                }, tx, cancellationToken: ct));
            var result = PlanView(row);
            await Db.Audit(db, tx, ctx, "price_plan_version.create", "PricePlanVersion", row.Id, null, result, now);
            return Results.Created($"/api/services/{id}/price-plan-versions", result);
        });
    }

    private static async Task<IResult> PublishVersion(Guid id, Db store, HttpContext ctx, TimeProvider time, CancellationToken ct)
    {
        await using var db = await store.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            var row = await db.QuerySingleOrDefaultAsync<PlanRow>(new CommandDefinition($"""
                SELECT {PlanColumns} FROM price_plan_versions WHERE id = @id FOR UPDATE
                """, new { id }, tx, cancellationToken: ct));
            if (row is null)
                throw Rule.Missing("price_plan_not_found", "料金プラン版が見つかりません。");
            if (row.State != "Draft")
                throw Rule.Conflict("price_plan_already_published", "公開済みの料金プラン版は変更できません。");

            var now = time.GetUtcNow();
            if (row.AvailableMonth <= Clock.Month(now))
                throw Rule.Conflict("invalid_available_month", "提供開始月が翌月以降の料金プラン版のみ公開できます。");
            var metric = await db.QuerySingleAsync<string?>(new CommandDefinition("""
                SELECT metric FROM services WHERE id = @ServiceId
                """, new { row.ServiceId }, tx, cancellationToken: ct));
            PlanDefinition? definition;
            try
            {
                var price = JsonSerializer.Deserialize<PriceDefinition>(row.Definition, Json);
                definition = price is null ? null : new PlanDefinition(price.Method.ToString(),
                    price.BaseAmount.ToString(CultureInfo.InvariantCulture), price.UnitPrice.ToString(CultureInfo.InvariantCulture),
                    price.BlockSize, price.Tiers?.Select(tier =>
                        (Tier?)new Tier(tier.UpTo, tier.UnitPrice.ToString(CultureInfo.InvariantCulture))).ToArray());
            }
            catch (JsonException)
            {
                throw Rule.Bad("invalid_price_definition", "下書きの料金定義の形式が正しくありません。");
            }
            if (ValidateDefinition(metric, definition) is { } problem)
                throw Rule.Bad("invalid_price_definition", problem);

            var published = await db.QuerySingleAsync<PlanRow>(new CommandDefinition($"""
                UPDATE price_plan_versions SET state = 'Published' WHERE id = @id AND state = 'Draft'
                RETURNING {PlanColumns}
                """, new { id }, tx, cancellationToken: ct));
            var result = PlanView(published);
            await Db.Audit(db, tx, ctx, "price_plan_version.publish", "PricePlanVersion", id, PlanView(row), result, now);
            return Results.Ok(result);
        });
    }

    private static Task<IResult> SchedulePriceChange(Guid id, PriceChange request, Db store, HttpContext ctx, TimeProvider time, CancellationToken ct) =>
        request.PricePlanVersionId == Guid.Empty
            ? throw Rule.Bad("invalid_price_plan", "料金プラン版を指定してください。")
            : Schedule(id, request.Month, request.Version, request.PricePlanVersionId, store, ctx, time, ct);

    private static Task<IResult> ScheduleTermination(Guid id, Termination request, Db store, HttpContext ctx, TimeProvider time, CancellationToken ct) =>
        Schedule(id, request.Month, request.Version, null, store, ctx, time, ct);

    private static async Task<IResult> Schedule(Guid id, string? monthText, int? version, Guid? planId,
        Db store, HttpContext ctx, TimeProvider time, CancellationToken ct)
    {
        var month = Clock.ParseMonth(monthText);
        if (version is <= 0)
            throw Rule.Bad("invalid_version", "更新版は1以上にしてください。");

        await using var db = await store.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            var tenantId = await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
                SELECT tenant_id FROM subscriptions WHERE id = @id
                """, new { id }, tx, cancellationToken: ct));
            if (tenantId is null)
                throw Rule.Missing("subscription_not_found", "サービス契約が見つかりません。");

            await Db.LockTenant(db, tx, tenantId.Value);
            await Db.LockMonth(db, tx, tenantId.Value, month);
            var subscription = await db.QuerySingleOrDefaultAsync<SubscriptionRow>(new CommandDefinition("""
                SELECT id, tenant_id AS TenantId, service_id AS ServiceId, started_at AS StartedAt, ends_at AS EndsAt, version
                FROM subscriptions WHERE id = @id AND tenant_id = @tenantId FOR UPDATE
                """, new { id, tenantId }, tx, cancellationToken: ct));
            if (subscription is null)
                throw Rule.Missing("subscription_not_found", "サービス契約が見つかりません。");
            if (version is not null && version != subscription.Version)
                throw Rule.Conflict("version_conflict", "契約が更新されています。読み直してから操作してください。");

            var now = time.GetUtcNow();
            if (month <= Clock.Month(now))
                throw Rule.Bad("invalid_month", "対象月は翌月以降にしてください。");
            var boundary = Clock.Start(month).UtcDateTime;
            if (boundary <= subscription.StartedAt || subscription.EndsAt <= boundary)
                throw Rule.Conflict("outside_subscription_period", "対象月の月初が契約の有効期間に含まれていません。");
            if (planId is null && subscription.EndsAt is not null)
                throw Rule.Conflict("termination_already_scheduled", "既存の終了予約は変更できません。");

            // Billing close also takes the tenant lock, so the affected range cannot close during this update.
            var closed = await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS (SELECT 1 FROM billing_periods
                    WHERE tenant_id = @tenantId AND month >= @month
                      AND (CAST(@endMonth AS date) IS NULL OR month < @endMonth) AND state = 'Closed')
                """, new
                {
                    tenantId, month,
                    endMonth = subscription.EndsAt is { } end ? Clock.Month(end) : (DateOnly?)null
                }, tx, cancellationToken: ct));
            if (closed)
                throw Rule.Conflict("billing_period_closed", "変更対象に締め済みの請求月が含まれています。");

            var tail = await db.QuerySingleOrDefaultAsync<AssignmentRow>(new CommandDefinition("""
                SELECT price_plan_version_id AS PricePlanVersionId, starts_at AS StartsAt, ends_at AS EndsAt
                FROM subscription_price_assignments WHERE subscription_id = @id ORDER BY starts_at DESC LIMIT 1
                """, new { id }, tx, cancellationToken: ct));
            if (tail is null || tail.EndsAt != subscription.EndsAt)
                throw Rule.Conflict("invalid_price_history", "契約の料金適用期間に不整合があります。");
            if (planId is not null && tail.StartsAt > now.UtcDateTime)
                throw Rule.Conflict("price_change_already_scheduled", "既に将来の料金変更が予約されています。");
            if (tail.StartsAt >= boundary)
                throw Rule.Conflict("price_change_after_termination", "終了月は予約済みの料金変更月より後にしてください。");

            if (planId is { } targetId)
            {
                var plan = await db.QuerySingleOrDefaultAsync<PlanRow>(new CommandDefinition($"""
                    SELECT {PlanColumns} FROM price_plan_versions WHERE id = @targetId AND service_id = @ServiceId
                    """, new { targetId, subscription.ServiceId }, tx, cancellationToken: ct));
                if (plan is null)
                    throw Rule.Missing("price_plan_not_found", "このサービスに指定された料金プラン版が見つかりません。");
                if (plan.State != "Published" || plan.AvailableMonth > month)
                    throw Rule.Conflict("price_plan_unavailable", "対象月に提供されている公開済みの料金プラン版を指定してください。");
            }

            var newEndsAt = planId is null ? boundary : subscription.EndsAt;
            var newVersion = await db.QuerySingleOrDefaultAsync<int?>(new CommandDefinition("""
                UPDATE subscriptions SET ends_at = @newEndsAt, version = version + 1
                WHERE id = @id AND version = @Version
                RETURNING version
                """, new { id, newEndsAt, subscription.Version }, tx, cancellationToken: ct));
            if (newVersion is null)
                throw Rule.Conflict("version_conflict", "契約が更新されています。読み直してから操作してください。");

            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE subscription_price_assignments SET ends_at = @boundary
                WHERE subscription_id = @id AND starts_at = @StartsAt
                """, new { id, boundary, tail.StartsAt }, tx, cancellationToken: ct));

            var previous = new { subscription.EndsAt, subscription.Version, priceAssignment = tail };
            if (planId is { } newPlanId)
            {
                var next = new AssignmentRow(newPlanId, boundary, newEndsAt);
                await db.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO subscription_price_assignments (subscription_id, price_plan_version_id, starts_at, ends_at)
                    VALUES (@id, @PricePlanVersionId, @StartsAt, @EndsAt)
                    """, new { id, next.PricePlanVersionId, next.StartsAt, next.EndsAt }, tx, cancellationToken: ct));
                    var result = new { id, pricePlanVersionId = newPlanId, month = Clock.Format(month), startsAt = boundary, version = newVersion.Value };
                await Db.Audit(db, tx, ctx, "subscription.schedule_price_change", "Subscription", id, previous,
                    new { version = newVersion.Value, endsAt = newEndsAt, priceAssignment = tail with { EndsAt = boundary }, newAssignment = next }, now);
                return Results.Ok(result);
            }

            var termination = new { id, month = Clock.Format(month), endsAt = boundary, version = newVersion.Value };
            await Db.Audit(db, tx, ctx, "subscription.schedule_termination", "Subscription", id, previous,
                new { termination.endsAt, termination.version, priceAssignment = tail with { EndsAt = boundary } }, now);
            return Results.Ok(termination);
        });
    }

    private static object PlanView(PlanRow plan) => new
    {
        plan.Id, plan.Version, plan.State, availableMonth = Clock.Format(plan.AvailableMonth), plan.Name, plan.UnitLabel,
        definition = JsonSerializer.Deserialize<PriceDefinition>(plan.Definition, Json)
    };

    private static string StoreDefinition(PlanDefinition definition) => JsonSerializer.Serialize(new
    {
        definition.Kind,
        baseAmount = decimal.Parse(definition.BaseAmount!, CultureInfo.InvariantCulture),
        unitPrice = decimal.Parse(definition.UnitPrice!, CultureInfo.InvariantCulture),
        definition.BlockSize,
        tiers = definition.Tiers!.Select(tier => new
        {
            tier!.UpTo,
            unitPrice = decimal.Parse(tier.UnitPrice!, CultureInfo.InvariantCulture)
        })
    }, Json);

    private static string? ValidateDefinition(string? metric, PlanDefinition? definition)
    {
        var kind = metric switch
        {
            null => "Fixed",
            "workflow_execution" => "Tiered",
            "active_user" => "UniqueUser",
            "processed_page" => "Block",
            _ => null
        };
        if (definition is null || kind is null || definition.Kind != kind)
            return "課金方式はサービスの計測メトリクスに合わせてください。";
        if (!TryMoney(definition.BaseAmount, out _) || !TryMoney(definition.UnitPrice, out var unitPrice))
            return "金額は小数点以下2桁以内の非負の十進数を文字列で入力してください。";
        if (kind == "Block" ? definition.BlockSize is not > 0 : definition.BlockSize is not null)
            return "ブロック従量の場合のみ、ブロックサイズを正の整数で指定してください。";
        if ((kind is "Fixed" or "Tiered") && unitPrice != 0)
            return "月額固定と段階従量では共通単価を0にしてください。";
        if (kind != "Tiered")
            return definition.Tiers is { Length: 0 } ? null : "段階設定は段階従量の場合のみ使用できます。";
        if (definition.Tiers is not { Length: > 0 } tiers)
            return "段階従量では最後に上限なしの段階を設定してください。";

        long previous = 0;
        for (var i = 0; i < tiers.Length; i++)
        {
            var tier = tiers[i];
            if (tier is null || !TryMoney(tier.UnitPrice, out _))
                return "段階ごとの単価は小数点以下2桁以内の非負の十進数を文字列で入力してください。";
            if (i == tiers.Length - 1)
                return tier.UpTo is null ? null : "最後の段階は上限なしにしてください。";
            if (tier.UpTo is not { } upper || upper <= previous)
                return "段階の有限上限は正の整数を昇順で重複なく設定してください。";
            previous = upper;
        }
        return null;
    }

    private static bool TryMoney(string? value, out decimal amount)
    {
        amount = default;
        if (string.IsNullOrEmpty(value) || !char.IsAsciiDigit(value[0]))
            return false;
        var point = value.IndexOf('.');
        if (point >= 0 && value.Length - point is not (2 or 3))
            return false;
        for (var i = 0; i < value.Length; i++)
            if (i != point && !char.IsAsciiDigit(value[i]))
                return false;
        return decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }

    private sealed record CreatePlan(string? Name, string? UnitLabel, string? AvailableMonth, PlanDefinition? Definition);
    private sealed record PriceChange(Guid PricePlanVersionId, string? Month, int? Version);
    private sealed record Termination(string? Month, int? Version);
    private sealed record PlanDefinition(string? Kind, string? BaseAmount, string? UnitPrice, long? BlockSize, Tier?[]? Tiers);
    private sealed record Tier([property: JsonRequired] long? UpTo, string? UnitPrice);

    private sealed class ServiceRow
    {
        public Guid Id { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Metric { get; set; }
        public bool Offered { get; set; }
    }

    private sealed class PlanRow
    {
        public Guid Id { get; set; }
        public Guid ServiceId { get; set; }
        public int Version { get; set; }
        public string State { get; set; } = "";
        public DateOnly AvailableMonth { get; set; }
        public string Definition { get; set; } = "";
        public string Name { get; set; } = "";
        public string UnitLabel { get; set; } = "";
    }

    private sealed class SubscriptionRow
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
        public Guid ServiceId { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime? EndsAt { get; set; }
        public int Version { get; set; }
    }

    private sealed record AssignmentRow(Guid PricePlanVersionId, DateTime StartsAt, DateTime? EndsAt);
}
