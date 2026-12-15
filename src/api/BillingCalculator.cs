using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Saas.Api;

public enum PricingMethod
{
    Fixed,
    Tiered,
    UniqueUser,
    Block
}

public sealed record PriceTier(
    long? UpTo,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    decimal UnitPrice);

public sealed record PriceDefinition(
    [property: JsonPropertyName("kind"), JsonConverter(typeof(JsonStringEnumConverter<PricingMethod>))]
    PricingMethod Method,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    decimal BaseAmount,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    decimal UnitPrice = 0,
    long? BlockSize = null,
    IReadOnlyList<PriceTier>? Tiers = null);

public sealed record TierCharge(long? UpTo, decimal UnitPrice, long Quantity, decimal Amount);

public sealed record BillingLine(long AmountYen, long? BlockCount, IReadOnlyList<TierCharge> Tiers);

public sealed record BillingTotals(long SubtotalYen, long TaxYen, long TotalYen);

public readonly record struct BillingMonth(DateTimeOffset Start, DateTimeOffset End)
{
    public bool Contains(DateTimeOffset instant) => instant >= Start && instant < End;

    public bool Overlaps(DateTimeOffset start, DateTimeOffset? end) =>
        start < End && (end is null || (end > Start && end > start));
}

public static class BillingCalculator
{
    // Quantity is already scoped to a single contract and billing month; UniqueUser takes the distinct count.
    public static BillingLine Calculate(PriceDefinition price, long quantity)
    {
        ArgumentNullException.ThrowIfNull(price);
        ArgumentOutOfRangeException.ThrowIfNegative(quantity);
        ValidateMoney(price.BaseAmount, nameof(price.BaseAmount));
        ValidateMoney(price.UnitPrice, nameof(price.UnitPrice));

        var amount = price.BaseAmount;
        long? blockCount = null;
        IReadOnlyList<TierCharge> tiers = Array.Empty<TierCharge>();

        switch (price.Method)
        {
            case PricingMethod.Fixed:
                break;
            case PricingMethod.Tiered:
                tiers = CalculateTiers(price.Tiers, quantity);
                foreach (var tier in tiers)
                {
                    amount += tier.Amount;
                }
                break;
            case PricingMethod.UniqueUser:
                amount += quantity * price.UnitPrice;
                break;
            case PricingMethod.Block:
                if (price.BlockSize is not > 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(price.BlockSize), "Block size must be positive.");
                }
                var size = price.BlockSize.Value;
                blockCount = quantity / size + (quantity % size == 0 ? 0 : 1);
                amount += blockCount.Value * price.UnitPrice;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(price.Method), "Unknown pricing method.");
        }

        return new BillingLine((long)decimal.Floor(amount), blockCount, tiers);
    }

    public static BillingTotals CalculateTotals(IEnumerable<long> amountsYen)
    {
        ArgumentNullException.ThrowIfNull(amountsYen);
        long subtotal = 0;
        foreach (var amount in amountsYen)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(amount);
            subtotal = checked(subtotal + amount);
        }

        var tax = subtotal / 10;
        return new BillingTotals(subtotal, tax, checked(subtotal + tax));
    }

    public static long CountUniqueUsers(IEnumerable<string> userIds) =>
        userIds.Distinct(StringComparer.Ordinal).LongCount();

    public static BillingMonth GetJstMonth(DateOnly month)
    {
        var start = new DateTimeOffset(month.Year, month.Month, 1, 0, 0, 0, TimeSpan.FromHours(9));
        return new BillingMonth(start, start.AddMonths(1));
    }

    private static IReadOnlyList<TierCharge> CalculateTiers(IReadOnlyList<PriceTier>? tiers, long quantity)
    {
        if (tiers is null || tiers.Count == 0 || tiers[^1].UpTo is not null)
        {
            throw new ArgumentException("Tiered prices must end with an unbounded tier.", nameof(tiers));
        }

        var charges = new TierCharge[tiers.Count];
        long previous = 0;
        for (var i = 0; i < tiers.Count; i++)
        {
            var tier = tiers[i];
            ValidateMoney(tier.UnitPrice, nameof(tier.UnitPrice));
            if (i < tiers.Count - 1 && (tier.UpTo is null || tier.UpTo <= previous))
            {
                throw new ArgumentException("Finite tier limits must be strictly increasing and positive.", nameof(tiers));
            }

            var end = tier.UpTo ?? quantity;
            var count = Math.Max(0, Math.Min(quantity, end) - previous);
            charges[i] = new TierCharge(tier.UpTo, tier.UnitPrice, count, count * tier.UnitPrice);
            previous = end;
        }

        return Array.AsReadOnly(charges);
    }

    private static void ValidateMoney(decimal amount, string parameter)
    {
        if (amount < 0 || decimal.Round(amount, 2) != amount)
        {
            throw new ArgumentOutOfRangeException(parameter, "Money must be nonnegative with at most two fractional digits.");
        }
    }
}
