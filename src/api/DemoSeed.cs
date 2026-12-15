using Dapper;

namespace Saas.Api;

internal static class DemoSeed
{
    public static async Task Run(Db data)
    {
        await using var db = await data.Open();
        await using var tx = await db.BeginTransactionAsync();
        await db.ExecuteAsync(await ReadSql("DemoSeed"), transaction: tx);
        await db.ExecuteAsync(await ReadSql("DemoPortfolio"), transaction: tx);
        await db.ExecuteAsync(await ReadSql("DemoNames"), transaction: tx);

        var periods = await db.QueryAsync<(Guid TenantId, DateOnly Month)>(
            "SELECT tenant_id, month FROM demo_months_to_close ORDER BY tenant_id, month", transaction: tx);
        foreach (var (tenantId, month) in periods)
            await BillingEndpoints.ClosePeriod(db, tx, tenantId, month, TimeProvider.System, "demo:seed", "demo-portfolio");
        await tx.CommitAsync();
        Console.WriteLine("Demo catalog, portfolio and November 2026 billing example are available.");
    }

    private static async Task<string> ReadSql(string name)
    {
        using var stream = typeof(DemoSeed).Assembly.GetManifestResourceStream($"Saas.Api.{name}.sql")!;
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
