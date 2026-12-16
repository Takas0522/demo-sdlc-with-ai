using System.Net.Mail;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Saas.Api;

public static partial class SalesEndpoints
{
    private static async Task<IResult> ListTenants(Db database, Guid? customerId, int? page, int? pageSize, CancellationToken ct)
    {
        var (offset, limit) = Db.Paging(page, pageSize);
        await using var db = await database.Open(ct);
        return Results.Ok(await db.QueryAsync<TenantSummary>(
            """
            select t.*, c.name as customer_name
            from tenants t join customers c on c.id = t.customer_id
            where (@CustomerId is null or t.customer_id = @CustomerId)
            order by t.code, t.id limit @Limit offset @Offset
            """, new { CustomerId = customerId, Limit = limit, Offset = offset }));
    }

    private static async Task<IResult> GetTenant(Db database, Guid id, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await database.Open(ct);
        await using var tx = db.BeginTransaction(deferred: true);
        var tenant = await db.QuerySingleOrDefaultAsync<TenantSummary>(
            """
            select t.*, c.name as customer_name
            from tenants t join customers c on c.id = t.customer_id where t.id = @Id
            """, new { Id = id }, tx) ?? throw Rule.Missing("tenant_not_found", "テナントが見つかりません。");
        var administrators = await db.QueryAsync<Administrator>(
            "select * from tenant_administrators where tenant_id = @Id order by active desc, name, id",
            new { Id = id }, tx);
        var subscriptions = await db.QueryAsync<Subscription>(
            SubscriptionSql + "where s.tenant_id = @Id order by s.started_at desc, s.id", new { Id = id, Now = clock.GetUtcNow() }, tx);
        await tx.CommitAsync(ct);
        return Results.Ok(new { tenant.Id, tenant.CustomerId, tenant.CustomerName, tenant.Code, tenant.Name,
            tenant.State, tenant.Version, administrators, subscriptions });
    }

    private static async Task<IResult> CreateTenant(Db database, TenantCreateInput body, HttpContext ctx, TimeProvider clock, CancellationToken ct)
    {
        var code = Required(body.Code, "テナントコード");
        var name = Required(body.Name, "テナント名");
        var customerId = RequiredId(body.CustomerId, "顧客");
        var id = Guid.NewGuid();
        await using var db = await database.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            await FindCustomer(db, customerId, tx);
            var tenant = await db.QuerySingleOrDefaultAsync<Tenant>(
                """
                insert into tenants (id, customer_id, code, name, state)
                values (@Id, @CustomerId, @Code, @Name, 'Provisioned')
                on conflict (code) do nothing returning *
                """, new { Id = id, CustomerId = customerId, Code = code, Name = name }, tx)
                ?? throw Rule.Conflict("tenant_code_exists", "このテナントコードは使用済みです。");
            var now = clock.GetUtcNow();
            await InsertTenantState(db, tx, id, tenant.State, now);
            await Db.Audit(db, tx, ctx, "tenant.create", "Tenant", id, null, tenant, now);
            return Results.Created($"/api/tenants/{id}", tenant);
        });
    }

    private static Task<IResult> ActivateTenant(Db database, Guid id, VersionInput body, HttpContext ctx, TimeProvider clock, CancellationToken ct)
        => ChangeTenantState(database, id, body.Version, "Provisioned", "Active", "tenant.activate", null, ctx, clock, ct);

    private static Task<IResult> SuspendTenant(Db database, Guid id, CancellationInput body, HttpContext ctx, TimeProvider clock, CancellationToken ct)
        => ChangeTenantState(database, id, body.Version, "Active", "Suspended", "tenant.suspend", Required(body.Reason, "停止理由"), ctx, clock, ct);

    private static Task<IResult> ResumeTenant(Db database, Guid id, VersionInput body, HttpContext ctx, TimeProvider clock, CancellationToken ct)
        => ChangeTenantState(database, id, body.Version, "Suspended", "Active", "tenant.resume", null, ctx, clock, ct);

    private static async Task<IResult> ChangeTenantState(Db database, Guid id, long? version, string from, string to,
        string operation, string? reason, HttpContext ctx, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await database.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            await Db.RequireTenant(db, tx, id);
            var now = clock.GetUtcNow();
            var before = await FindTenant(db, id, tx);
            CheckVersion(version, before.Version);
            if (before.State != from)
                throw Rule.Conflict("invalid_tenant_transition", "現在のテナント状態ではこの操作を実行できません。");
            if (from == "Suspended" && !await HasAdministrator(db, tx, id))
                throw Rule.Conflict("administrator_required", "再開するには有効な管理者が必要です。");

            var previous = await db.ExecuteAsync(
                """
                update tenant_state_history set ended_at = @Now
                where tenant_id = @Id and ended_at is null and state = @From and started_at <= @Now
                """, new { Id = id, From = from, Now = now }, tx);
            if (previous != 1)
                throw Rule.Conflict("tenant_history_conflict", "テナント状態履歴を更新できません。再読込してください。");
            await InsertTenantState(db, tx, id, to, now);
            var after = await db.QuerySingleAsync<Tenant>(
                "update tenants set state = @To, version = version + 1 where id = @Id returning *", new { Id = id, To = to }, tx);
            await Db.Audit(db, tx, ctx, operation, "Tenant", id, before, new { tenant = after, reason }, now);
            return Results.Ok(after);
        });
    }

    private static async Task<IResult> AddAdministrator(Db database, Guid id, AdministratorInput body,
        HttpContext ctx, TimeProvider clock, CancellationToken ct)
    {
        var name = Required(body.Name, "管理者名");
        var email = Required(body.Email, "メールアドレス");
        if (!MailAddress.TryCreate(email, out var address) || address.Address != email)
            throw Rule.Bad("invalid_administrator_email", "メールアドレスの形式が正しくありません。");
        var adminId = Guid.NewGuid();
        await using var db = await database.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            await Db.RequireTenant(db, tx, id);
            var now = clock.GetUtcNow();
            CheckAdministratorState(await FindTenant(db, id, tx));
            var admin = await db.QuerySingleOrDefaultAsync<Administrator>(
                """
                insert into tenant_administrators (id, tenant_id, name, email)
                values (@AdminId, @Id, @Name, @Email)
                on conflict (tenant_id, lower(email)) where active do nothing returning *
                """, new { Id = id, AdminId = adminId, Name = name, Email = email }, tx)
                ?? throw Rule.Conflict("administrator_email_exists", "このテナントには同じメールアドレスの有効な管理者がいます。");
            await Db.Audit(db, tx, ctx, "tenant_administrator.create", "TenantAdministrator", adminId, null,
                new { admin.TenantId, admin.Active }, now);
            return Results.Created($"/api/tenants/{id}/administrators/{adminId}", admin);
        });
    }

    private static async Task<IResult> DeactivateAdministrator(Db database, Guid id, Guid adminId,
        HttpContext ctx, TimeProvider clock, CancellationToken ct)
    {
        await using var db = await database.Open(ct);
        return await Db.Tx(db, async tx =>
        {
            await Db.RequireTenant(db, tx, id);
            var now = clock.GetUtcNow();
            var tenant = await FindTenant(db, id, tx);
            var admin = await db.QuerySingleOrDefaultAsync<Administrator>(
                "select * from tenant_administrators where tenant_id = @Id and id = @AdminId",
                new { Id = id, AdminId = adminId }, tx)
                ?? throw Rule.Missing("administrator_not_found", "管理者が見つかりません。");
            if (!admin.Active)
                return Results.Ok(admin);
            CheckAdministratorState(tenant);
            if (await db.ExecuteScalarAsync<bool>(
                """
                select exists(select 1 from subscriptions s where s.tenant_id = @Id
                    and s.started_at <= @Now and (s.ends_at is null or s.ends_at > @Now))
                  and not exists(select 1 from tenant_administrators a
                    where a.tenant_id = @Id and a.active and a.id <> @AdminId)
                """, new { Id = id, AdminId = adminId, Now = now }, tx))
                throw Rule.Conflict("last_administrator", "契約が有効なテナントでは最後の管理者を無効化できません。");

            var after = await db.QuerySingleAsync<Administrator>(
                "update tenant_administrators set active = false where tenant_id = @Id and id = @AdminId returning *",
                new { Id = id, AdminId = adminId }, tx);
            await Db.Audit(db, tx, ctx, "tenant_administrator.deactivate", "TenantAdministrator", adminId,
                new { admin.TenantId, admin.Active }, new { after.TenantId, after.Active }, now);
            return Results.Ok(after);
        });
    }

    private static void CheckAdministratorState(Tenant tenant)
    {
        if (tenant.State is not ("Active" or "Suspended"))
            throw Rule.Conflict("tenant_not_activated", "テナントをアクティベーションしてから管理者を設定してください。");
    }

    private static async Task<Tenant> FindTenant(SqliteConnection db, Guid id, SqliteTransaction tx)
        => await db.QuerySingleOrDefaultAsync<Tenant>("select * from tenants where id = @Id", new { Id = id }, tx)
            ?? throw Rule.Missing("tenant_not_found", "テナントが見つかりません。");

    private static Task<bool> HasAdministrator(SqliteConnection db, SqliteTransaction tx, Guid id)
        => db.ExecuteScalarAsync<bool>(
            "select exists(select 1 from tenant_administrators where tenant_id = @Id and active)", new { Id = id }, tx);

    private static Task InsertTenantState(SqliteConnection db, SqliteTransaction tx, Guid id, string state, DateTimeOffset now)
        => db.ExecuteAsync(
            "insert into tenant_state_history (tenant_id, state, started_at) values (@Id, @State, @Now)",
            new { Id = id, State = state, Now = now }, tx);

    public sealed record TenantCreateInput(Guid? CustomerId, string? Code, string? Name);
    public sealed record AdministratorInput(string? Name, string? Email);

    private class Tenant
    {
        public Guid Id { get; init; }
        public Guid CustomerId { get; init; }
        public string Code { get; init; } = "";
        public string Name { get; init; } = "";
        public string State { get; init; } = "";
        public long Version { get; init; }
    }

    private sealed class TenantSummary : Tenant
    {
        public string CustomerName { get; init; } = "";
    }

    private sealed class Administrator
    {
        public Guid Id { get; init; }
        public Guid TenantId { get; init; }
        public string Name { get; init; } = "";
        public string Email { get; init; } = "";
        public bool Active { get; init; }
    }
}
