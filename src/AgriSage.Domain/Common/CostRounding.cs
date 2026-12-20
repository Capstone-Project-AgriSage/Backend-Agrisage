namespace AgriSage.Domain.Common;

// Single source of the rounding rules (coding rule #61, database design §35.1 / §35.10).
// VND inputs must be whole dong; computed transaction amounts round once, half away from zero.
public static class CostRounding
{
    public const int UnitCostDecimals = 6;
    public const int MoneyDecimals = 0;

    // JSON numbers must survive JavaScript and Dart client round trips exactly.
    public const decimal MaxMoney = 9_007_199_254_740_991m;

    public static bool IsMoney(decimal value) => value == decimal.Truncate(value)
        && value >= -MaxMoney && value <= MaxMoney;

    // Ratios are not money and retain two decimal places.
    public static decimal RoundPercent(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    // Suggested VND purchase prices use the nearest thousand; costing retains its original precision.
    public static decimal RoundPurchasePrice(decimal value) => value <= 0 ? 0 :
        Math.Max(1_000m, Math.Round(value / 1_000m, 0, MidpointRounding.AwayFromZero) * 1_000m);

    public static decimal RoundUnitCost(decimal value) =>
        Math.Round(value, UnitCostDecimals, MidpointRounding.AwayFromZero);

    // Allocate a source's stored cost cumulatively so the final accepted return consumes its exact remainder.
    public static decimal AllocateReturnedCost(decimal sourceCost, long sourceQuantity, long alreadyReturned,
        decimal alreadyAllocated, long quantity)
    {
        Guard.UnitCost(sourceCost);
        Guard.UnitCost(alreadyAllocated);
        Guard.Positive(sourceQuantity);
        Guard.Positive(quantity);
        if (alreadyReturned < 0 || alreadyReturned > sourceQuantity - quantity)
            throw new Exceptions.DomainException("Returned quantity exceeds the original cost source.");
        if (alreadyAllocated != RoundUnitCost(sourceCost * alreadyReturned / sourceQuantity))
            throw new Exceptions.DomainException("Historical returned cost requires reconciliation before another return.");
        var target = RoundUnitCost(sourceCost * (alreadyReturned + quantity) / sourceQuantity);
        var value = target - alreadyAllocated;
        if (value < 0 || target > sourceCost)
            throw new Exceptions.DomainException("Historical returned cost requires reconciliation before another return.");
        return value;
    }

    // Computed monetary values only; never use for unit costing or percentages.
    public static decimal RoundMoney(decimal value) =>
        Math.Round(value, MoneyDecimals, MidpointRounding.AwayFromZero);
}
