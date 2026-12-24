using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;

namespace AgriSage.UnitTests.Domain.Features.Inventory;

public class InventoryLotTests
{
    private static readonly DateOnly Today = new(2026, 9, 1);

    private static InventoryLot CreateLot(DateOnly? expiryDate = null) =>
        new(Guid.NewGuid(), "LOT-A", expiryDate: expiryDate ?? Today.AddMonths(6));

    private static InventoryLot CreateStockedLot(long quantity, decimal unitCost)
    {
        var lot = CreateLot();
        lot.ReceiveStock(quantity, unitCost);
        return lot;
    }

    [Fact]
    public void Count_adjustment_preserves_physical_buckets_and_reservations()
    {
        var lot = CreateStockedLot(150, 8880);
        lot.ConfirmPackaging(Guid.NewGuid(), 50, 2, 50);
        lot.Reserve(50, Today, InventoryPackagingKind.Whole);
        lot.Reserve(10, Today, InventoryPackagingKind.Loose);
        var change = lot.AdjustCount(-5, null, 2, 45);
        Assert.Equal(145, lot.Balance.QuantityOnHand);
        Assert.Equal(2, lot.Balance.WholePackageCount);
        Assert.Equal(45, lot.Balance.LooseBaseQuantity);
        Assert.Equal(60, lot.Balance.QuantityReserved);
        Assert.Equal(44400, change.TotalCost);
        Assert.Equal(145 * 8880, lot.Balance.TotalCostValue);
    }

    [Fact]
    public void A_loose_reservation_opens_whole_packages_on_its_own_when_loose_stock_is_short()
    {
        var lot = CreateStockedLot(813, 1000);
        lot.ConfirmPackaging(Guid.NewGuid(), 20, 40, 13);
        lot.Reserve(15, Today, InventoryPackagingKind.Loose);
        Assert.Equal(39, lot.Balance.WholePackageCount);
        Assert.Equal(33, lot.Balance.LooseBaseQuantity);
        Assert.Equal(18, lot.Balance.AvailableLooseBaseQuantity);
        lot.Reserve(10, Today, InventoryPackagingKind.Loose);
        Assert.Equal(39, lot.Balance.WholePackageCount);
        var issued = lot.IssueReserved(25, Today, InventoryPackagingKind.Loose);
        Assert.Equal(-25, issued.QuantityDelta);
        Assert.Equal(788, lot.Balance.QuantityOnHand);
        Assert.Equal(8, lot.Balance.LooseBaseQuantity);
    }

    [Fact]
    public void A_loose_reservation_never_opens_packages_already_reserved_whole()
    {
        var lot = CreateStockedLot(45, 1000);
        lot.ConfirmPackaging(Guid.NewGuid(), 20, 2, 5);
        lot.Reserve(20, Today, InventoryPackagingKind.Whole);
        lot.Reserve(25, Today, InventoryPackagingKind.Loose);
        Assert.Equal(1, lot.Balance.WholePackageCount);
        Assert.Throws<DomainException>(() => lot.Reserve(20, Today, InventoryPackagingKind.Whole));
    }

    [Fact]
    public void A_loose_reservation_larger_than_loose_and_free_packages_is_refused_without_opening()
    {
        var lot = CreateStockedLot(45, 1000);
        lot.ConfirmPackaging(Guid.NewGuid(), 20, 2, 5);
        Assert.Throws<DomainException>(() => lot.Reserve(46, Today, InventoryPackagingKind.Loose));
        Assert.Equal(2, lot.Balance.WholePackageCount);
        Assert.Equal(5, lot.Balance.LooseBaseQuantity);
    }

    [Theory]
    [InlineData(0, 145)]
    [InlineData(2, 9)]
    [InlineData(2, 44)]
    public void Count_adjustment_rejects_reserved_bucket_loss_or_inconsistent_total(long whole, long loose)
    {
        var lot = CreateStockedLot(150, 8880);
        lot.ConfirmPackaging(Guid.NewGuid(), 50, 2, 50);
        lot.Reserve(50, Today, InventoryPackagingKind.Whole);
        lot.Reserve(10, Today, InventoryPackagingKind.Loose);
        Assert.Throws<DomainException>(() => lot.AdjustCount(-5, null, whole, loose));
        Assert.Equal(150, lot.Balance.QuantityOnHand);
        Assert.Equal(50, lot.Balance.LooseBaseQuantity);
    }

    // 2026-12-24: writing off one damaged packet wiped the counts, so the whole lot could no longer be sold.
    [Theory]
    [InlineData(InventoryPackagingKind.Loose, 3, 40, 10)]  // from the loose units
    [InlineData(InventoryPackagingKind.Loose, 15, 39, 18)] // loose units run short: one box is opened
    [InlineData(InventoryPackagingKind.Whole, 40, 38, 13)] // two sealed boxes
    [InlineData(InventoryPackagingKind.Whole, 3, 39, 30)]  // three packets of one box: the rest of it is loose
    public void Damaged_goods_leave_a_counted_lot_and_keep_its_counts(InventoryPackagingKind kind, long quantity, long whole, long loose)
    {
        var lot = CreateStockedLot(813, 1000);
        lot.ConfirmPackaging(Guid.NewGuid(), 20, 40, 13);
        Assert.True(lot.CanIssueUnreserved(quantity, kind));
        var change = lot.IssueUnreserved(quantity, kind);
        Assert.Equal((-quantity, quantity * 1000m), (change.QuantityDelta, change.TotalCost));
        Assert.Equal((whole, loose), (lot.Balance.WholePackageCount!.Value, lot.Balance.LooseBaseQuantity!.Value));
        Assert.Equal(whole * 20 + loose, lot.Balance.QuantityOnHand);
        lot.Reserve(1, Today, InventoryPackagingKind.Loose);
    }

    [Fact]
    public void Damaged_goods_never_take_reserved_packages_and_leave_the_lot_as_it_was()
    {
        var lot = CreateStockedLot(45, 1000);
        lot.ConfirmPackaging(Guid.NewGuid(), 20, 2, 5);
        lot.Reserve(40, Today, InventoryPackagingKind.Whole);
        Assert.False(lot.CanIssueUnreserved(3, InventoryPackagingKind.Whole));
        Assert.False(lot.CanIssueUnreserved(6, InventoryPackagingKind.Loose));
        Assert.Throws<DomainException>(() => lot.IssueUnreserved(3, InventoryPackagingKind.Whole));
        Assert.Throws<DomainException>(() => lot.IssueUnreserved(6, InventoryPackagingKind.Loose));
        Assert.Equal((45L, 2L, 5L), (lot.Balance.QuantityOnHand, lot.Balance.WholePackageCount!.Value, lot.Balance.LooseBaseQuantity!.Value));
    }

    [Theory]
    [InlineData(2, 5, 38, 8)]
    [InlineData(1, 15, 38, 18)] // loose units run short: a second box is opened
    [InlineData(40, 13, 0, 0)]
    public void Goods_thrown_away_leave_as_the_boxes_and_loose_units_named(long boxes, long units, long whole, long loose)
    {
        var lot = CreateStockedLot(813, 1000);
        lot.ConfirmPackaging(Guid.NewGuid(), 20, 40, 13);
        lot.IssueCounted(boxes, units);
        Assert.Equal((whole, loose), (lot.Balance.WholePackageCount!.Value, lot.Balance.LooseBaseQuantity!.Value));
        Assert.Equal(whole * 20 + loose, lot.Balance.QuantityOnHand);
    }

    [Fact]
    public void Reserved_boxes_and_units_are_never_thrown_away()
    {
        var lot = CreateStockedLot(45, 1000);
        lot.ConfirmPackaging(Guid.NewGuid(), 20, 2, 5);
        lot.Reserve(20, Today, InventoryPackagingKind.Whole);
        lot.Reserve(2, Today, InventoryPackagingKind.Loose);
        Assert.False(lot.CanIssueCounted(2, 0));
        Assert.False(lot.CanIssueCounted(1, 4));
        Assert.Throws<DomainException>(() => lot.IssueCounted(1, 4));
        Assert.Equal((2L, 5L, 45L), (lot.Balance.WholePackageCount!.Value, lot.Balance.LooseBaseQuantity!.Value, lot.Balance.QuantityOnHand));
        lot.IssueCounted(1, 3);
        Assert.Equal((1L, 2L), (lot.Balance.WholePackageCount!.Value, lot.Balance.LooseBaseQuantity!.Value));
    }

    [Theory]
    [InlineData(13, 0, 7, 41, 0)]    // 13 + 7 loose is one full box
    [InlineData(13, 0, 27, 42, 0)]
    [InlineData(13, 0, 3, 40, 16)]
    [InlineData(33, 0, 7, 40, 40)]   // more than a box was already loose: it stays loose
    [InlineData(13, 10, 7, 40, 20)]  // ten are reserved as loose units: they are not packed away
    public void A_stocktake_surplus_keeps_a_counted_lot_counted(long knownLoose, long reserved, long surplus, long whole, long loose)
    {
        var lot = CreateStockedLot(800 + knownLoose, 1000);
        lot.ConfirmPackaging(Guid.NewGuid(), 20, 40, knownLoose);
        if (reserved > 0) lot.Reserve(reserved, Today, InventoryPackagingKind.Loose);
        lot.ReceiveCountedSurplus(surplus, 1000);
        Assert.Equal((whole, loose), (lot.Balance.WholePackageCount!.Value, lot.Balance.LooseBaseQuantity!.Value));
        Assert.Equal(whole * 20 + loose, lot.Balance.QuantityOnHand);
    }

    [Fact]
    public void A_lot_never_counted_gives_out_damaged_goods_and_stays_uncounted()
    {
        var lot = CreateStockedLot(45, 1000);
        lot.IssueUnreserved(3, InventoryPackagingKind.Loose);
        Assert.Equal(42, lot.Balance.QuantityOnHand);
        Assert.False(lot.Balance.PackagingConfirmed);
    }

    // 2026-12-11: a restocked sales return wiped the counts, so the lot could no longer be sold in any packaging.
    [Theory]
    [InlineData(20, 20, 41, 13)]   // one sealed box of 20 comes back as a whole box
    [InlineData(200, 200, 50, 13)] // a carton of 10 boxes comes back as 10 whole boxes
    [InlineData(1, 3, 40, 16)]     // three single packets come back as loose stock
    public void Returned_stock_keeps_the_whole_and_loose_counts(long soldConversion, long returned, long whole, long loose)
    {
        var lot = CreateStockedLot(813, 1000);
        var box = Guid.NewGuid();
        lot.ConfirmPackaging(box, 20, 40, 13);
        lot.ReceiveReturnedStock(returned, 1000, soldConversion);
        Assert.True(lot.Balance.PackagingConfirmed);
        Assert.Equal(box, lot.Balance.StockPackagingId);
        Assert.Equal(whole, lot.Balance.WholePackageCount);
        Assert.Equal(loose, lot.Balance.LooseBaseQuantity);
        Assert.Equal(813 + returned, lot.Balance.QuantityOnHand);
    }

    [Fact]
    public void Returned_stock_into_a_lot_never_counted_stays_uncounted()
    {
        var lot = CreateStockedLot(100, 1000);
        lot.ReceiveReturnedStock(20, 1000, 20);
        Assert.False(lot.Balance.PackagingConfirmed);
        Assert.Equal(120, lot.Balance.QuantityOnHand);
    }

    [Fact]
    public void Fractional_wac_preserves_inventory_value_and_issue_cost_until_the_lot_is_empty()
    {
        var lot = CreateStockedLot(20, 3_500_000m);
        lot.ReceiveStock(1, 4_195_700m);

        Assert.Equal(3_533_128.571429m, lot.Balance.AverageUnitCost);
        Assert.Equal(74_195_700m, lot.Balance.TotalCostValue);
        Assert.NotEqual(21 * 3_533_129m, lot.Balance.TotalCostValue);

        lot.Reserve(1, Today);
        var first = lot.IssueReserved(1, Today);
        Assert.Equal(3_533_128.571429m, first.TotalCost);
        Assert.Equal(74_195_700m, first.TotalCost + lot.Balance.TotalCostValue);

        lot.Reserve(20, Today);
        var last = lot.IssueReserved(20, Today);
        Assert.Equal(74_195_700m, first.TotalCost + last.TotalCost);
        Assert.Equal(0m, lot.Balance.TotalCostValue);
    }

    [Fact]
    public void Receiving_updates_weighted_average_cost_per_lot()
    {
        // Example from database design §25.
        var lot = CreateStockedLot(100, 100_000m);

        var change = lot.ReceiveStock(100, 110_000m);

        Assert.Equal(100, change.QuantityDelta);
        Assert.Equal(11_000_000m, change.TotalCost);
        Assert.Equal(200, lot.Balance.QuantityOnHand);
        Assert.Equal(21_000_000m, lot.Balance.TotalCostValue);
        Assert.Equal(105_000m, lot.Balance.AverageUnitCost);
    }

    [Fact]
    public void Reservation_cannot_exceed_available_quantity()
    {
        var lot = CreateStockedLot(10, 1_000m);
        lot.Reserve(8, Today);

        Assert.Throws<DomainException>(() => lot.Reserve(3, Today));

        Assert.Equal(8, lot.Balance.QuantityReserved);
        Assert.Equal(2, lot.Balance.AvailableQuantity);
        Assert.Equal(10, lot.Balance.QuantityOnHand);
    }

    [Theory]
    [InlineData(InventoryLotStatus.Quarantined)]
    [InlineData(InventoryLotStatus.Blocked)]
    [InlineData(InventoryLotStatus.Expired)]
    [InlineData(InventoryLotStatus.Depleted)]
    public void Non_active_lot_cannot_be_reserved_or_sold(InventoryLotStatus status)
    {
        var lot = CreateStockedLot(10, 1_000m);
        lot.Reserve(2, Today);
        lot.ChangeStatus(status);

        Assert.Throws<DomainException>(() => lot.Reserve(1, Today));
        Assert.Throws<DomainException>(() => lot.IssueReserved(2, Today));
    }

    [Fact]
    public void Lot_past_its_expiry_date_cannot_be_reserved_but_expiring_today_can()
    {
        var expired = CreateLot(expiryDate: Today.AddDays(-1));
        expired.ReceiveStock(10, 1_000m);
        var expiringToday = CreateLot(expiryDate: Today);
        expiringToday.ReceiveStock(10, 1_000m);

        Assert.Throws<DomainException>(() => expired.Reserve(1, Today));
        expiringToday.Reserve(1, Today);
        Assert.Equal(1, expiringToday.Balance.QuantityReserved);
    }

    [Fact]
    public void Sale_issues_reserved_stock_at_average_cost()
    {
        var lot = CreateStockedLot(10, 1_000m);
        lot.Reserve(4, Today);

        var change = lot.IssueReserved(4, Today);

        Assert.Equal(-4, change.QuantityDelta);
        Assert.Equal(1_000m, change.UnitCost);
        Assert.Equal(4_000m, change.TotalCost);
        Assert.Equal(6, change.QuantityOnHandAfter);
        Assert.Equal(6_000m, change.TotalCostValueAfter);
        Assert.Equal(0, lot.Balance.QuantityReserved);
    }

    [Fact]
    public void Sale_cannot_exceed_reserved_quantity()
    {
        var lot = CreateStockedLot(10, 1_000m);
        lot.Reserve(2, Today);

        Assert.Throws<DomainException>(() => lot.IssueReserved(3, Today));
        Assert.Equal(10, lot.Balance.QuantityOnHand);
    }

    [Fact]
    public void Adjustment_out_cannot_take_reserved_stock()
    {
        var lot = CreateStockedLot(10, 1_000m);
        lot.Reserve(8, Today);

        Assert.Throws<DomainException>(() => lot.IssueUnreserved(3));

        lot.IssueUnreserved(2);
        Assert.Equal(8, lot.Balance.QuantityOnHand);
        Assert.Equal(8, lot.Balance.QuantityReserved);
    }

    [Fact]
    public void Issuance_that_empties_the_lot_takes_the_exact_remaining_cost()
    {
        var lot = CreateLot();
        lot.ReceiveStock(1, 3.333334m);
        lot.ReceiveStock(2, 3.333333m);
        lot.Reserve(3, Today);
        Assert.Equal(10m, lot.Balance.TotalCostValue);
        Assert.Equal(3.333333m, lot.Balance.AverageUnitCost);

        var change = lot.IssueReserved(3, Today);

        // 3 × 3.333333 = 9.999999; the last issuance takes the full 10 so no value is lost.
        Assert.Equal(10m, change.TotalCost);
        Assert.Equal(3.333333m, change.UnitCost);
        Assert.Equal(0, lot.Balance.QuantityOnHand);
        Assert.Equal(0m, lot.Balance.TotalCostValue);
        Assert.Null(lot.Balance.AverageUnitCost);
    }

    [Fact]
    public void Reversing_an_inflow_removes_it_at_its_own_cost()
    {
        var lot = CreateStockedLot(100, 100_000m);
        lot.ReceiveStock(100, 110_000m);

        var change = lot.RemoveStockAtCost(100, 110_000m);

        Assert.Equal(-100, change.QuantityDelta);
        Assert.Equal(100, lot.Balance.QuantityOnHand);
        Assert.Equal(10_000_000m, lot.Balance.TotalCostValue);
    }

    [Fact]
    public void Release_cannot_exceed_reserved_quantity()
    {
        var lot = CreateStockedLot(10, 1_000m);
        lot.Reserve(2, Today);

        Assert.Throws<DomainException>(() => lot.ReleaseReservation(3));

        lot.ReleaseReservation(2);
        Assert.Equal(0, lot.Balance.QuantityReserved);
    }

    [Fact]
    public void Unit_cost_with_more_than_6_decimals_is_rejected()
    {
        var lot = CreateLot();

        Assert.Throws<DomainException>(() => lot.ReceiveStock(1, 1.0000001m));
        Assert.Equal(0, lot.Balance.QuantityOnHand);
    }

    [Fact]
    public void Balance_cannot_be_deleted_directly()
    {
        var lot = CreateLot();

        Assert.Throws<DomainException>(() => lot.Balance.MarkDeleted(Guid.NewGuid(), DateTimeOffset.UtcNow));
    }
}
