using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Saas.Api;

internal static class DemoSeed
{
    private static readonly (string Code, string Name, string? Metric, string PlanName, string Unit, string Definition)[] Catalog =
    [
        ("TEAM", "Aoba TeamHub", null, "TeamHub 標準", "月",
            """{"kind":"Fixed","baseAmount":12000,"unitPrice":0,"blockSize":null,"tiers":[]}"""),
        ("FLOW", "Aoba Flow", "workflow_execution", "Flow 標準", "回",
            """{"kind":"Tiered","baseAmount":0,"unitPrice":0,"blockSize":null,"tiers":[{"upTo":1000,"unitPrice":0},{"upTo":10000,"unitPrice":2},{"upTo":null,"unitPrice":1.50}]}"""),
        ("INSIGHT", "Aoba Insight", "active_user", "Insight 標準", "人",
            """{"kind":"UniqueUser","baseAmount":0,"unitPrice":800,"blockSize":null,"tiers":[]}"""),
        ("DOC", "Aoba DocScan", "processed_page", "DocScan 標準", "ページ",
            """{"kind":"Block","baseAmount":0,"unitPrice":200,"blockSize":100,"tiers":[]}""")
    ];

    private static readonly (string Slug, string Name)[] Profiles =
    [
        ("kohaku", "琥珀デザイン工房"), ("nagi", "凪浜物流企画"), ("komorebi", "木漏れ日教材社"),
        ("sango", "珊瑚デジタル制作"), ("hisui", "翡翠食品ラボ"), ("tsumugi", "紬野アパレル企画"),
        ("shizuku", "雫坂メディア"), ("akatsuki", "暁野設備サービス"), ("seiran", "青嵐リサーチ"),
        ("hinata", "日向森ストア企画"), ("ayame", "菖蒲台印刷ラボ"), ("meguru", "巡風モビリティ企画")
    ];

    public static async Task Run(Db data)
    {
        await using var db = await data.Open();
        await using var tx = db.BeginTransaction(deferred: false);
        var seed = new SeedWriter(db, tx);
        await seed.WriteCatalog();
        await seed.WriteBillingExample();
        await seed.WritePortfolio(TimeProvider.System.GetUtcNow());
        await tx.CommitAsync();
        Console.WriteLine("Demo catalog, portfolio and November 2026 billing example are available.");
    }

    // Match the stable IDs of the original fictional fixtures.
    private static Guid Key(string name) => Guid.ParseExact(Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(name))), "N");

    private sealed class SeedWriter(SqliteConnection db, SqliteTransaction tx)
    {
        private Task<int> Write(string sql, object values) => db.ExecuteAsync(sql, values, tx);

        public async Task WriteCatalog()
        {
            foreach (var (code, name, metric, planName, unit, definition) in Catalog)
            {
                var serviceId = Key($"service-{code}");
                await Write("""
                    insert into services (id, code, name, metric) values (@Id, @Code, @Name, @Metric)
                    on conflict (id) do nothing
                    """, new { Id = serviceId, Code = code, Name = name, Metric = metric });
                await Write("""
                    insert into price_plan_versions (id, service_id, version, state, available_month, definition, name, unit_label)
                    values (@Id, @ServiceId, 1, 'Published', '2026-01-01', @Definition, @PlanName, @Unit)
                    on conflict (id) do nothing
                    """, new { Id = Key($"price-{code}"), ServiceId = serviceId, Definition = definition, PlanName = planName, Unit = unit });
            }
        }

        public async Task WriteBillingExample()
        {
            var customerId = Key("demo-hokusei-customer");
            if (!await AddCustomer(customerId, "HOKUSEI", "北星商事")) return;
            var tenantId = Key("demo-hokusei-tenant");
            var orderId = Key("demo-hokusei-order");
            var month = new DateOnly(2026, 11, 1);
            var starts = Clock.Start(month).AddHours(9);
            await AddTenant(tenantId, customerId, "hokusei-hq", "北星商事 本社", "Active");
            await AddState(tenantId, "Provisioned", starts.AddMinutes(-1), starts);
            await AddState(tenantId, "Active", starts);
            await AddAdmin(Key("demo-hokusei-admin"), tenantId, "北星 管理担当", "hokusei@example.test");
            await AddOrder(orderId, customerId, tenantId, "ORD-HOKUSEI-001", "Fulfilled");
            foreach (var (code, _, metric, _, _, _) in Catalog)
            {
                var contract = Key($"demo-contract-{code}");
                await AddLine(orderId, code, month, Key($"demo-line-{code}"), tenantId, contract, starts);
                if (metric is null) continue;
                for (var batch = 1; batch <= (code == "FLOW" ? 2 : 1); batch++)
                {
                    var count = code switch { "FLOW" => batch == 1 ? 10000 : 2500, "INSIGHT" => 10, _ => 1 };
                    await AddBatch(Key($"demo-batch-{code}{batch}"), contract, metric, count, "demo-seed", new { },
                        n => (starts.AddDays(1).AddSeconds(n), code == "DOC" ? 250 : 1,
                            code == "INSIGHT" ? $"demo-user-{n % 3}" : null));
                }
            }
        }

        public async Task WritePortfolio(DateTimeOffset now)
        {
            var month = Clock.Month(now);
            string[] adminNames = ["山吹 直人", "水森 さやか", "柊木 亮介", "花園 真央", "朝凪 悠", "小春 智也"];
            for (var num = 1; num <= Profiles.Length; num++)
            {
                var (slug, name) = Profiles[num - 1];
                var prefix = $"sample-{slug}";
                var customerId = Key($"{prefix}:customer");
                if (!await AddCustomer(customerId, $"C{num:D4}", name)) continue;
                for (var branch = 1; branch <= (num <= 8 ? 2 : 1); branch++)
                {
                    var tenantId = Key($"{prefix}:tenant:{branch}");
                    var orderId = Key($"{prefix}:order:{branch}");
                    var state = branch == 1 && num % 5 == 0 ? "Suspended"
                        : branch == 2 && num % 4 == 1 ? "Provisioned" : "Active";
                    var orderState = branch == 2 && num % 4 != 0 ? "Confirmed" : "Fulfilled";
                    var activated = Clock.Start(month.AddMonths(-2)).AddDays(num).AddHours(9);
                    var starts = activated.AddHours(2);
                    DateTimeOffset? suspended = state == "Suspended" ? Clock.Start(month.AddMonths(-1)).AddDays(15).AddHours(10) : null;
                    await AddTenant(tenantId, customerId, slug + (branch == 1 ? "-hq" : "-branch"),
                        name + (branch == 1 ? " 本社" : " 支店"), state);
                    await AddState(tenantId, "Provisioned", activated.AddDays(-1), state == "Provisioned" ? null : activated);
                    if (state != "Provisioned")
                    {
                        await AddState(tenantId, "Active", activated, suspended);
                        if (!(branch == 2 && num % 4 == 2))
                            await AddAdmin(Key($"{tenantId}:admin"), tenantId, adminNames[(num + branch) % 6], $"admin-{slug}-{branch}@example.test");
                    }
                    if (suspended is { } suspendedAt) await AddState(tenantId, "Suspended", suspendedAt);
                    await AddOrder(orderId, customerId, tenantId, $"ORD-{num:D4}-{branch}", orderState);
                    string[] codes = branch == 2 ? ["TEAM", "FLOW"] : (num % 3) switch
                    {
                        0 => ["TEAM", "FLOW", "INSIGHT"], 1 => ["TEAM", "FLOW", "DOC"], _ => ["TEAM", "INSIGHT", "DOC"]
                    };
                    foreach (var code in codes)
                    {
                        var lineId = Key($"{orderId}:{code}");
                        var contract = Key($"{lineId}:contract");
                        var fulfilled = orderState == "Fulfilled" || (num % 4 == 3 && code == "TEAM");
                        await AddLine(orderId, code, month.AddMonths(-2).AddDays(num), lineId, tenantId,
                            fulfilled ? contract : null, starts);
                        if (!fulfilled || code == "TEAM") continue;
                        var metric = Catalog.Single(service => service.Code == code).Metric!;
                        for (var offset = 0; offset <= 2; offset++)
                        {
                            var usageMonth = month.AddMonths(-offset);
                            var monthStart = Clock.Start(usageMonth);
                            var from = starts > monthStart ? starts : monthStart;
                            var to = new[] { now, suspended ?? now, Clock.Start(usageMonth.AddMonths(1)) }.Min();
                            if (to - from < TimeSpan.FromHours(1)) continue;
                            var count = code switch
                            {
                                "FLOW" => 300 + 97 * num + 51 * offset,
                                "INSIGHT" => 24 + 6 * num + 4 * offset,
                                _ => 6 + 2 * num + offset
                            };
                            await AddBatch(Key($"{contract}:{Clock.Format(usageMonth)}"), contract, metric, count, "demo-portfolio",
                                new { source = "demo-portfolio", from, to },
                                n => (from.AddTicks((to - from).Ticks * n / (count + 1)),
                                    code == "DOC" ? 5 + (n * 7 + num) % 46 : 1,
                                    code == "INSIGHT" ? $"demo-user-{n % (4 + num)}" : null));
                        }
                    }
                    await Db.Audit(db, tx, "demo:seed", "demo-portfolio", "demo.seed_tenant", "Tenant", tenantId,
                        null, new { state, orderId, orderState }, now);
                    if (branch == 1 && num <= 6)
                        for (var offset = 1; offset <= (num <= 3 ? 2 : 1); offset++)
                            await BillingEndpoints.ClosePeriod(db, tx, tenantId, month.AddMonths(-offset),
                                TimeProvider.System, "demo:seed", "demo-portfolio");
                }

                (string Suffix, string State, bool Enabled)[] extras =
                [
                    ("DRAFT", "Draft", num % 3 == 1), ("CANCEL", "Cancelled", num % 3 == 2),
                    ("OPEN", "Confirmed", num % 3 == 0), ("ADD", "Confirmed", num % 5 == 0)
                ];
                foreach (var (suffix, state, enabled) in extras)
                {
                    if (!enabled) continue;
                    var orderId = Key($"{prefix}:order:{suffix}");
                    await AddOrder(orderId, customerId, suffix == "OPEN" ? null : Key($"{prefix}:tenant:1"), $"ORD-{num:D4}-{suffix}", state);
                    var code = (num % 3) switch { 0 => "DOC", 1 => "INSIGHT", _ => "FLOW" };
                    await AddLine(orderId, code, month, Key($"{orderId}:{code}"));
                    await Db.Audit(db, tx, "demo:seed", "demo-portfolio", "demo.seed_order", "SalesOrder", orderId, null, new { state }, now);
                }
            }
        }

        private async Task<bool> AddCustomer(Guid id, string code, string name) => await Write("""
            insert into customers (id, code, name) values (@Id, @Code, @Name) on conflict (id) do nothing
            """, new { Id = id, Code = code, Name = name }) > 0;

        private Task AddTenant(Guid id, Guid customerId, string code, string name, string state) => Write("""
            insert into tenants (id, customer_id, code, name, state) values (@Id, @CustomerId, @Code, @Name, @State)
            """, new { Id = id, CustomerId = customerId, Code = code, Name = name, State = state });

        private Task AddState(Guid tenantId, string state, DateTimeOffset starts, DateTimeOffset? ends = null) => Write("""
            insert into tenant_state_history (tenant_id, state, started_at, ended_at) values (@TenantId, @State, @Starts, @Ends)
            """, new { TenantId = tenantId, State = state, Starts = starts, Ends = ends });

        private Task AddAdmin(Guid id, Guid tenantId, string name, string email) => Write("""
            insert into tenant_administrators (id, tenant_id, name, email) values (@Id, @TenantId, @Name, @Email)
            """, new { Id = id, TenantId = tenantId, Name = name, Email = email });

        private Task AddOrder(Guid id, Guid customerId, Guid? tenantId, string number, string state) => Write("""
            insert into sales_orders (id, customer_id, tenant_id, number, state) values (@Id, @CustomerId, @TenantId, @Number, @State)
            """, new { Id = id, CustomerId = customerId, TenantId = tenantId, Number = number, State = state });

        private async Task AddLine(Guid orderId, string code, DateOnly desiredStart, Guid lineId,
            Guid? tenantId = null, Guid? contract = null, DateTimeOffset? starts = null)
        {
            var serviceId = Key($"service-{code}");
            var priceId = Key($"price-{code}");
            await Write("""
                insert into sales_order_lines (id, order_id, service_id, price_plan_version_id, desired_start)
                values (@LineId, @OrderId, @ServiceId, @PriceId, @DesiredStart)
                """, new { LineId = lineId, OrderId = orderId, ServiceId = serviceId, PriceId = priceId, DesiredStart = desiredStart });
            if (contract is null) return;
            await Write("""
                insert into subscriptions (id, tenant_id, order_line_id, service_id, started_at)
                values (@Contract, @TenantId, @LineId, @ServiceId, @Starts);
                insert into subscription_price_assignments (subscription_id, price_plan_version_id, starts_at)
                values (@Contract, @PriceId, @Starts);
                """, new { Contract = contract, TenantId = tenantId, LineId = lineId, ServiceId = serviceId, PriceId = priceId, Starts = starts });
        }

        private async Task AddBatch(Guid batchId, Guid contract, string metric, int count, string source,
            object conditions, Func<int, (DateTimeOffset At, int Quantity, string? UserId)> createEvent)
        {
            await Write("""
                insert into usage_generation_batches (id, subscription_id, idempotency_key, request_hash, conditions, result)
                values (@BatchId, @Contract, @BatchId, @Source, @Conditions, @Result)
                """, new { BatchId = batchId, Contract = contract, Source = source, Conditions = Db.Json(conditions),
                    Result = Db.Json(new { id = batchId, eventCount = count }) });
            await Write("""
                insert into usage_events (id, batch_id, subscription_id, external_id, occurred_at, metric, quantity, user_id)
                values (@Id, @BatchId, @Contract, @ExternalId, @At, @Metric, @Quantity, @UserId)
                """, Enumerable.Range(1, count).Select(n =>
            {
                var externalId = $"{batchId}:{n}";
                var (at, quantity, userId) = createEvent(n);
                return new { Id = Key(externalId), BatchId = batchId, Contract = contract, ExternalId = externalId,
                    At = at, Metric = metric, Quantity = quantity, UserId = userId };
            }));
        }
    }
}
