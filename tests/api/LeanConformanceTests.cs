using System.Text.Json;
using Saas.Api;
using Xunit;

namespace Saas.Api.Tests;

public sealed class LeanConformanceTests
{
    [Fact]
    public void BillingImplementationMatchesExecutableLeanSpecification()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "lean-conformance.json")));
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        var cases = root.GetProperty("cases").EnumerateArray().ToArray();
        Assert.NotEmpty(cases);

        foreach (var item in cases)
        {
            var input = item.GetProperty("price");
            var method = Enum.Parse<PricingMethod>(input.GetProperty("method").GetString()!);
            var price = new PriceDefinition(
                method,
                input.GetProperty("baseCents").GetInt64() / 100m,
                input.GetProperty("unitCents").GetInt64() / 100m,
                input.GetProperty("blockSize").GetInt64(),
                input.GetProperty("tiers").EnumerateArray().Select(tier => new PriceTier(
                    tier.GetProperty("upTo").ValueKind == JsonValueKind.Null ? null : tier.GetProperty("upTo").GetInt64(),
                    tier.GetProperty("unitCents").GetInt64() / 100m)).ToArray());
            var result = BillingCalculator.Calculate(price, item.GetProperty("quantity").GetInt64());

            Assert.Equal(item.GetProperty("expectedYen").GetInt64(), result.AmountYen);
            var blocks = item.GetProperty("expectedBlocks");
            Assert.Equal(blocks.ValueKind == JsonValueKind.Null ? (long?)null : blocks.GetInt64(), result.BlockCount);
        }

        foreach (var item in root.GetProperty("users").EnumerateArray())
        {
            var users = item.GetProperty("ids").EnumerateArray().Select(user => user.GetString()!);
            Assert.Equal(item.GetProperty("expectedCount").GetInt64(), BillingCalculator.CountUniqueUsers(users));
        }

        foreach (var item in root.GetProperty("invoices").EnumerateArray())
        {
            var lines = item.GetProperty("lines").EnumerateArray().Select(line => line.GetInt64());
            Assert.Equal(new BillingTotals(
                item.GetProperty("subtotal").GetInt64(),
                item.GetProperty("tax").GetInt64(),
                item.GetProperty("total").GetInt64()), BillingCalculator.CalculateTotals(lines));
        }
    }
}
