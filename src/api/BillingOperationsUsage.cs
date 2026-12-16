using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Saas.Api;

public static partial class BillingEndpoints
{
    private static async Task<IResult> GenerateUsage(UsageRequest body, HttpContext ctx,
        Db store, TimeProvider clock, CancellationToken ct)
    {
        var header = ctx.Request.Headers["Idempotency-Key"];
        if (header.Count != 1 || !Guid.TryParseExact(header[0], "D", out var key) || key == Guid.Empty)
            throw Rule.Bad("invalid_idempotency_key", "Idempotency-Key に UUID を指定してください。");

        if (body.SubscriptionId is not Guid subscriptionId || subscriptionId == Guid.Empty ||
            !TryInstant(body.From, out var from) || !TryInstant(body.To, out var to) ||
            body.Seed is not int seed || body.EventCount is not int count || count is < 1 or > 10_000 ||
            body.UserCount is not int users || users < 1 || users > count || body.PageCount is <= 0 ||
            from > to)
            throw Rule.Bad("invalid_usage_request", "契約、期間、seed、イベント数 (1〜10,000)、ユーザー数 (1〜イベント数) を指定してください。");

        var month = Clock.Month(from);
        if (month.Year is < 2 or > 9998 || month != Clock.Month(to))
            throw Rule.Bad("invalid_usage_period", "生成期間は同一の請求月内に指定してください。");

        var conditions = new UsageConditions(subscriptionId, from, to, seed, count, users, body.PageCount);
        var json = Db.Json(conditions);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

        await using var db = await store.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            var existing = await FindBatch(db, tx, key);
            if (existing is not null) return ReplayBatch(existing, hash);

            var tenantId = await db.QuerySingleOrDefaultAsync<Guid?>("""
                select tenant_id from subscriptions where id = @SubscriptionId
                """, new { SubscriptionId = subscriptionId }, tx)
                ?? throw Rule.Missing("subscription_not_found", "契約が見つかりません。");
            if (await PeriodState(db, tx, tenantId, month) == Closed)
                throw Rule.Conflict("billing_period_closed", "締め済み月には利用実績を登録できません。");

            var subscription = await db.QuerySingleOrDefaultAsync<UsageSubscription>("""
                select sub.started_at as StartedAt, sub.ends_at as EndsAt, svc.metric
                from subscriptions sub join services svc on svc.id = sub.service_id
                where sub.id = @SubscriptionId and sub.tenant_id = @TenantId
                """, new { SubscriptionId = subscriptionId, TenantId = tenantId }, tx)
                ?? throw Rule.Missing("subscription_not_found", "契約が見つかりません。");

            var now = clock.GetUtcNow();
            if (to > now)
                throw Rule.Bad("usage_in_future", "未来の利用実績は生成できません。");
            if (from < subscription.StartedAt || (subscription.EndsAt is { } end && to >= end))
                throw Rule.Conflict("usage_outside_subscription", "生成期間は契約の有効期間内に指定してください。");
            if (subscription.Metric is not (Workflow or ActiveUser or ProcessedPage))
                throw Rule.Conflict("usage_not_metered", "固定月額のサービスでは利用実績を生成できません。");
            var metric = subscription.Metric;
            if ((metric == ProcessedPage) != body.PageCount.HasValue)
                throw Rule.Bad("invalid_page_count", "処理ページサービスの場合のみ、1イベント当たりのページ数を指定してください。");

            var activeIntervals = await db.QueryAsync<ActiveInterval>("""
                select started_at, ended_at
                from tenant_state_history
                where tenant_id = @TenantId and state = 'Active'
                  and started_at <= @To and (ended_at is null or (ended_at > @From and ended_at > started_at))
                order by started_at
                """, new { TenantId = tenantId, From = from, To = to }, tx);
            var coveredUntil = from;
            var activeThroughout = false;
            foreach (var interval in activeIntervals)
            {
                if (interval.StartedAt > coveredUntil) break;
                if (interval.EndedAt is null || interval.EndedAt > to)
                {
                    activeThroughout = true;
                    break;
                }
                if (interval.EndedAt.Value > coveredUntil) coveredUntil = interval.EndedAt.Value;
            }
            if (!activeThroughout)
                throw Rule.Conflict("tenant_not_active_during_usage", "生成期間中、テナントが稼働していない時間があります。");

            var batchId = Guid.NewGuid();
            var pages = body.PageCount ?? 1;
            var response = new
            {
                id = batchId,
                subscriptionId,
                month = Clock.Format(month),
                metric,
                eventCount = count,
                quantity = metric == ActiveUser ? users : (long)count * pages,
                userCount = metric == ActiveUser ? users : 0
            };
            var result = Db.Json(response);
            await db.ExecuteAsync("""
                insert into usage_generation_batches (id, subscription_id, idempotency_key, request_hash, conditions, result)
                values (@Id, @SubscriptionId, @Key, @Hash, @Conditions, @Result)
                """, new { Id = batchId, SubscriptionId = subscriptionId, Key = key, Hash = hash, Conditions = json, Result = result }, tx);
            var random = new Random(seed);
            var fromTicks = from.UtcTicks;
            var durationTicks = to.UtcTicks - fromTicks;
            await db.ExecuteAsync("""
                insert into usage_events (id, batch_id, subscription_id, external_id, occurred_at, metric, quantity, user_id)
                values (@Id, @BatchId, @SubscriptionId, @ExternalId, @OccurredAt, @Metric, @Quantity, @UserId)
                """, Enumerable.Range(0, count).Select(i => new
            {
                Id = Guid.NewGuid(),
                BatchId = batchId,
                SubscriptionId = subscriptionId,
                ExternalId = $"{batchId:D}:{(i + 1).ToString(CultureInfo.InvariantCulture)}",
                OccurredAt = new DateTimeOffset(fromTicks + random.NextInt64(durationTicks + 1), TimeSpan.Zero),
                Metric = metric,
                Quantity = pages,
                UserId = metric == ActiveUser
                    ? $"demo-user-{(i < users ? i : random.Next(users)).ToString(CultureInfo.InvariantCulture)}" : null
            }), tx);

            await Db.Audit(db, tx, ctx, "GenerateUsage", "UsageGenerationBatch", batchId, null,
                new { conditions, result = response }, now);
            return Results.Ok(response);
        });
    }

    private static Task<SavedBatch?> FindBatch(SqliteConnection db, SqliteTransaction tx, Guid key) =>
        db.QuerySingleOrDefaultAsync<SavedBatch>("""
            select request_hash as RequestHash, result as Result
            from usage_generation_batches where idempotency_key = @Key
            """, new { Key = key }, tx);

    private static IResult ReplayBatch(SavedBatch batch, string hash) => batch.RequestHash == hash
        ? Results.Ok(Db.ReadJson(batch.Result))
        : throw Rule.Conflict("idempotency_conflict", "同じ冪等キーは同じ生成条件でのみ再送できます。");

    private static bool TryInstant(string? text, out DateTimeOffset value)
    {
        value = default;
        if (text is null || !(text.EndsWith('Z') || (text.Length >= 6 && text[^6] is '+' or '-' && text[^3] == ':')))
            return false;
        if (!DateTimeOffset.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed))
            return false;
        value = parsed.ToUniversalTime();
        return true;
    }

    private sealed record UsageRequest(Guid? SubscriptionId, string? From, string? To,
        int? Seed, int? EventCount, int? UserCount, int? PageCount);

    private sealed record UsageConditions(Guid SubscriptionId, DateTimeOffset From, DateTimeOffset To,
        int Seed, int EventCount, int UserCount, int? PageCount);

    private sealed record UsageSubscription
    {
        public DateTimeOffset StartedAt { get; init; }
        public DateTimeOffset? EndsAt { get; init; }
        public string? Metric { get; init; }
    }

    private sealed class ActiveInterval
    {
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset? EndedAt { get; set; }
    }

    private sealed record SavedBatch
    {
        public string RequestHash { get; init; } = "";
        public string Result { get; init; } = "";
    }
}
