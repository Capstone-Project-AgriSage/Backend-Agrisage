using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Inventory.Entities;

namespace AgriSage.UnitTests.Domain;

public class WholeDongPolicyTests
{
    [Theory]
    [InlineData(0.5,1)] [InlineData(-0.5,-1)] [InlineData(100.49,100)] [InlineData(100.5,101)]
    public void Computed_money_rounds_once_half_away_from_zero(decimal value, decimal expected) =>
        Assert.Equal(expected, CostRounding.RoundMoney(value));

    [Theory]
    [InlineData(0.01)] [InlineData(100.5)] [InlineData(10000000000000000)]
    public void Inputs_are_rejected_without_silent_rounding(decimal value) => Assert.False(CostRounding.IsMoney(value));

    [Theory]
    [InlineData(9007199254740991, true)]
    [InlineData(-9007199254740991, true)]
    [InlineData(9007199254740992, false)]
    [InlineData(-9007199254740992, false)]
    [InlineData(9999999999999999, false)]
    public void Transaction_money_must_round_trip_through_all_clients(decimal value, bool valid) =>
        Assert.Equal(valid, CostRounding.IsMoney(value));

    [Theory]
    [InlineData(0, 0.000001)]
    [InlineData(1, 0)]
    [InlineData(1, 16.666666)]
    [InlineData(1, 16.666668)]
    [InlineData(1, 20)]
    public void A_later_return_cannot_absorb_a_historical_cost_error(long previousQuantity, decimal previousCost) =>
        Assert.Throws<DomainException>(() => CostRounding.AllocateReturnedCost(100m, 6, previousQuantity, previousCost, 1));

    [Fact]
    public void Percentages_and_base_costs_keep_their_own_precision()
    {
        Assert.Equal(16.67m, CostRounding.RoundPercent(100m/6));
        Assert.Equal(16.666667m, CostRounding.RoundUnitCost(100m/6));
    }

    [Fact]
    public void Receipt_preserves_exact_value_and_issues_conserve_cost_across_packaging_splits()
    {
        var lot = new InventoryLot(Guid.NewGuid());
        var receipt = lot.ReceiveWholePackages(6, 16.666667m, Guid.NewGuid(), 6, 100m);
        Assert.Equal(100m, receipt.TotalCost);
        Assert.Equal(100m, lot.Balance.TotalCostValue);
        var costs = Enumerable.Range(0,6).Select(_ => lot.IssueUnreserved(1).TotalCost).ToArray();
        Assert.Equal(16.666667m,costs[0]);
        Assert.Equal(100m,costs.Sum());
        Assert.Equal(0m,lot.Balance.TotalCostValue);
        Assert.Equal(0,lot.Balance.QuantityOnHand);
    }

    [Fact]
    public void Inconsistent_exact_receipt_cost_cannot_mutate_stock()
    {
        var lot = new InventoryLot(Guid.NewGuid());
        Assert.Throws<DomainException>(() => lot.ReceiveStock(6,16.666667m,101m));
        Assert.Equal(0,lot.Balance.QuantityOnHand);
    }
    [Theory]
    [InlineData(3)] [InlineData(6)] [InlineData(18)]
    public void Repeated_returns_restore_the_exact_source_cost_including_the_last_micro_dong(int sourceQuantity)
    {
        var lot = new InventoryLot(Guid.NewGuid());
        decimal allocated = 0m;
        for (var quantity = 0; quantity < sourceQuantity; quantity++)
        {
            var cost = CostRounding.AllocateReturnedCost(100m, sourceQuantity, quantity, allocated, 1);
            lot.ReceiveReturnedStock(1, CostRounding.RoundUnitCost(100m/sourceQuantity), sourceQuantity, cost);
            allocated += cost;
        }
        Assert.Equal(100m, allocated);
        Assert.Equal(100m, lot.Balance.TotalCostValue);
        Assert.Equal(sourceQuantity, lot.Balance.QuantityOnHand);
        Assert.Throws<DomainException>(() => CostRounding.AllocateReturnedCost(100m, 6, 6, 100m, 1));
        Assert.Throws<DomainException>(() => CostRounding.AllocateReturnedCost(100m, 6, 1, 40m, 1));
    }
}
