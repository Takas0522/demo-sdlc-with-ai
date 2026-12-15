using System.Text.Json;
using Saas.Api;
using Xunit;

namespace Saas.Api.Tests;

public sealed class BillingCalculatorTests
{
    private static readonly PriceDefinition Team = new(PricingMethod.Fixed, 12_000m);
    private static readonly PriceDefinition Flow = new(PricingMethod.Tiered, 0m, Tiers:
        [new(1_000, 0m), new(10_000, 2m), new(null, 1.50m)]);
    private static readonly PriceDefinition Insight = new(PricingMethod.UniqueUser, 0m, 800m);
    private static readonly PriceDefinition Doc = new(PricingMethod.Block, 0m, 200m, BlockSize: 100);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1_000, 0)]
    [InlineData(1_001, 2)]
    [InlineData(10_000, 18_000)]
    [InlineData(10_001, 18_001)]
    public void FlowUsesMarginalTiers(long executions, long expectedYen)
    {
        Assert.Equal(expectedYen, BillingCalculator.Calculate(Flow, executions).AmountYen);
    }

    [Fact]
    public void TierAmountsAndBaseAreAddedBeforeTruncatingTheLine()
    {
        var price = new PriceDefinition(PricingMethod.Tiered, 0.30m, Tiers: [new(1, 0.35m), new(null, 0.35m)]);

        var line = BillingCalculator.Calculate(price, 2);

        Assert.Equal(1, line.AmountYen);
        Assert.Equal(new TierCharge[] { new(1, 0.35m, 1, 0.35m), new(null, 0.35m, 1, 0.35m) }, line.Tiers);
    }

    [Fact]
    public void StoredPriceDefinitionReadsAndWritesDecimalStringsAndPascalCaseKind()
    {
        const string json = """
            {"kind":"Tiered","baseAmount":"0.30","unitPrice":"0","blockSize":null,"tiers":[{"upTo":1,"unitPrice":"0.35"},{"upTo":null,"unitPrice":"0.35"}]}
            """;

        var price = JsonSerializer.Deserialize<PriceDefinition>(json, JsonSerializerOptions.Web)!;

        Assert.Equal(1, BillingCalculator.Calculate(price, 2).AmountYen);
        var stored = JsonSerializer.SerializeToElement(price, JsonSerializerOptions.Web);
        Assert.Equal("Tiered", stored.GetProperty("kind").GetString());
        Assert.Equal("0.30", stored.GetProperty("baseAmount").GetString());
        Assert.Equal("0", stored.GetProperty("unitPrice").GetString());
        Assert.Equal(1, stored.GetProperty("tiers")[0].GetProperty("upTo").GetInt64());
        Assert.Equal("0.35", stored.GetProperty("tiers")[0].GetProperty("unitPrice").GetString());
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 1, 200)]
    [InlineData(100, 1, 200)]
    [InlineData(101, 2, 400)]
    public void DocRoundsUpBlocks(long pages, long blocks, long expectedYen)
    {
        var line = BillingCalculator.Calculate(Doc, pages);

        Assert.Equal(blocks, line.BlockCount);
        Assert.Equal(expectedYen, line.AmountYen);
    }

    [Fact]
    public void BlockPricingUsesTheContractVersionAndHandlesLargeUsage()
    {
        var revisedPrice = Doc with { BaseAmount = 10.50m, BlockSize = 200, UnitPrice = 350.25m };
        var line = BillingCalculator.Calculate(revisedPrice, 201);

        Assert.Equal(711, line.AmountYen);
        Assert.Equal(2, line.BlockCount);
        Assert.Equal(92_233_720_368_547_759, BillingCalculator.Calculate(Doc with { UnitPrice = 0m }, long.MaxValue).BlockCount);
    }

    [Fact]
    public void InsightCountsEachUserOncePerContract()
    {
        var tenantAUsers = Enumerable.Repeat("shared-user", 10);
        string[] tenantBUsers = ["shared-user"];

        Assert.Equal(800, BillingCalculator.Calculate(Insight, BillingCalculator.CountUniqueUsers(tenantAUsers)).AmountYen);
        Assert.Equal(800, BillingCalculator.Calculate(Insight, BillingCalculator.CountUniqueUsers(tenantBUsers)).AmountYen);
        Assert.Equal(0, BillingCalculator.Calculate(Insight, BillingCalculator.CountUniqueUsers([])).AmountYen);
    }

    [Fact]
    public void TeamChargesTheFullBaseForContractsActiveAtAnyPointInTheMonth()
    {
        var november = BillingCalculator.GetJstMonth(new DateOnly(2026, 11, 1));
        var december = BillingCalculator.GetJstMonth(new DateOnly(2026, 12, 1));
        var startedOnLastDay = november.End.AddHours(-1);
        var endedAtDecemberStart = december.Start;

        long ChargeForMonth(BillingMonth month, DateTimeOffset start, DateTimeOffset? end) =>
            month.Overlaps(start, end) ? BillingCalculator.Calculate(Team, 0).AmountYen : 0;

        Assert.Equal(12_000, ChargeForMonth(november, startedOnLastDay, endedAtDecemberStart));
        // A stopped tenant with a continuing contract has no new usage but still pays the base.
        Assert.Equal(12_000, ChargeForMonth(november, november.Start.AddDays(-1), null));
        Assert.Equal(0, ChargeForMonth(december, startedOnLastDay, endedAtDecemberStart));
        Assert.Equal(0, ChargeForMonth(november, endedAtDecemberStart, null));
    }

    [Fact]
    public void EventAtMidnightJstBelongsOnlyToTheNextMonth()
    {
        var november = BillingCalculator.GetJstMonth(new DateOnly(2026, 11, 1));
        var december = BillingCalculator.GetJstMonth(new DateOnly(2026, 12, 1));
        var boundaryUtc = new DateTimeOffset(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);

        Assert.True(november.Contains(boundaryUtc.AddTicks(-1)));
        Assert.False(november.Contains(boundaryUtc));
        Assert.True(december.Contains(boundaryUtc));
    }

    [Fact]
    public void TaxIsTruncatedAfterSummingRoundedLines()
    {
        var price = new PriceDefinition(PricingMethod.UniqueUser, 0.09m, 5.90m);
        var a = BillingCalculator.Calculate(price, 1).AmountYen;
        var b = BillingCalculator.Calculate(price, 3).AmountYen;

        Assert.Equal(new BillingTotals(22, 2, 24), BillingCalculator.CalculateTotals([a, b]));
        Assert.Equal(new BillingTotals(0, 0, 0), BillingCalculator.CalculateTotals([]));
    }

    [Fact]
    public void NovemberDemoProducesTheDocumentedInvoice()
    {
        string[] views = ["a", "a", "b", "b", "a", "c", "a", "b", "c", "c"];
        var amounts = new[]
        {
            BillingCalculator.Calculate(Team, 0).AmountYen,
            BillingCalculator.Calculate(Flow, 12_500).AmountYen,
            BillingCalculator.Calculate(Insight, BillingCalculator.CountUniqueUsers(views)).AmountYen,
            BillingCalculator.Calculate(Doc, 250).AmountYen
        };

        Assert.Equal(new long[] { 12_000, 21_750, 2_400, 600 }, amounts);
        Assert.Equal(new BillingTotals(36_750, 3_675, 40_425), BillingCalculator.CalculateTotals(amounts));
    }

    [Fact]
    public void InvalidQuantitiesAndPricingAreRejectedEvenWithNoUsage()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BillingCalculator.Calculate(Team, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BillingCalculator.Calculate(Team with { BaseAmount = -0.01m }, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BillingCalculator.Calculate(Insight with { UnitPrice = 0.001m }, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BillingCalculator.Calculate(Doc with { BlockSize = 0 }, 0));
        Assert.Throws<ArgumentException>(() => BillingCalculator.Calculate(Flow with { Tiers = [new(1000, 0)] }, 0));
        Assert.Throws<ArgumentException>(() => BillingCalculator.Calculate(
            Flow with { Tiers = [new(1000, 0), new(1000, 1), new(null, 2)] }, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BillingCalculator.Calculate(Flow with { Tiers = [new(null, -0.01m)] }, 0));
    }
}
