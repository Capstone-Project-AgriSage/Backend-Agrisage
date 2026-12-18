using AgriSage.Application.Features.Inventory;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;

namespace AgriSage.UnitTests.Application.Inventory;

public class LotOpeningPlanTests
{
    private readonly Guid product = Guid.NewGuid();
    private readonly Guid bag = Guid.NewGuid();
    private readonly DateOnly today = new(2026, 12, 10);
    private LotPackagingMode Mode => new(product, bag, 50, "BAG", "KG");
    private InventoryLot Lot(string number, long whole, long loose, int? days = 30)
    {
        var lot = new InventoryLot(product, number, expiryDate: days.HasValue ? today.AddDays(days.Value) : null);
        lot.ReceiveStock(whole * 50 + loose, 8880);
        lot.ConfirmPackaging(bag, 50, whole, loose);
        return lot;
    }
    [Fact]
    public void Plan_uses_existing_loose_and_opens_minimum_packages_in_fefo_order_without_mutation()
    {
        var later = Lot("later", 10, 20, 60);
        var first = Lot("first", 1, 5, 10);
        var plan = LotPackagingService.PlanOpening(product, Mode, [later, first], today, 90, 0);
        Assert.Equal(25, plan.AvailableLoose);
        Assert.Equal(0, plan.Shortage);
        Assert.Equal(new[] { first.Id, later.Id }, plan.Lines.Select(l => l.LotId));
        Assert.All(plan.Lines, l => Assert.Equal(1, l.PackageCount));
        Assert.Equal(1, first.Balance.WholePackageCount);
        Assert.Equal(5, first.Balance.LooseBaseQuantity);
    }
    [Fact]
    public void Plan_preserves_reserved_stock_and_whole_packages_needed_in_same_cart()
    {
        var first = Lot("first", 3, 10, 10);
        var later = Lot("later", 2, 0, 60);
        first.Reserve(50, today, InventoryPackagingKind.Whole);
        first.Reserve(10, today, InventoryPackagingKind.Loose);
        var plan = LotPackagingService.PlanOpening(product, Mode, [later, first], today, 60, 100);
        Assert.Equal(0, plan.AvailableLoose);
        Assert.Equal(0, plan.Shortage);
        var line = Assert.Single(plan.Lines);
        Assert.Equal(later.Id, line.LotId);
        Assert.Equal(2, line.PackageCount);
    }
    [Fact]
    public void Plan_skips_expired_blocked_unconfirmed_lots_and_reports_real_shortage()
    {
        var expired = Lot("expired", 20, 0, -1);
        var blocked = Lot("blocked", 20, 0); blocked.ChangeStatus(InventoryLotStatus.Blocked);
        var unknown = Lot("unknown", 20, 0); unknown.ReceiveStock(1, 8880);
        var valid = Lot("valid", 1, 0);
        var plan = LotPackagingService.PlanOpening(product, Mode, [expired, blocked, unknown, valid], today, 60, 0);
        Assert.Equal(10, plan.Shortage);
        Assert.Equal(valid.Id, Assert.Single(plan.Lines).LotId);
    }
    [Fact]
    public void Sufficient_loose_stock_requires_no_opening()
    {
        var plan = LotPackagingService.PlanOpening(product, Mode, [Lot("loose", 2, 80)], today, 60, 50);
        Assert.Empty(plan.Lines);
        Assert.Equal(0, plan.Shortage);
    }
    [Fact]
    public void Older_cartons_are_opened_before_newer_loose_bottles_are_used()
    {
        var old = new InventoryLot(product, "OLD", expiryDate: today.AddDays(30));
        old.ReceiveStock(168, 1000); old.ConfirmPackaging(bag, 12, 14, 0);
        var recent = new InventoryLot(product, "NEW", expiryDate: today.AddDays(60));
        recent.ReceiveStock(4, 1000); recent.ConfirmPackaging(bag, 12, 0, 4);
        var plan = LotPackagingService.PlanOpening(product, new(product, bag, 12, "CARTON", "BOTTLE"),
            [recent, old], today, 4, 0);
        Assert.Equal(4, plan.AvailableLoose);
        Assert.Equal(0, plan.Shortage);
        Assert.Equal(old.Id, Assert.Single(plan.Lines).LotId);
        Assert.Equal(1, plan.Lines[0].PackageCount);
    }
    [Theory]
    [InlineData(0, true)]
    [InlineData(30, true)]
    [InlineData(31, false)]
    [InlineData(600, false)]
    public void Existing_loose_avoids_opening_unless_the_earlier_lot_is_urgent(int days, bool urgent)
    {
        var early = Lot("early", 232, 0, days);
        var later = Lot("later", 0, 49, 800);
        var plan = LotPackagingService.PlanOpening(product, Mode, [later, early], today, 1, 0);
        Assert.Equal(0, plan.Shortage);
        if (urgent) Assert.Equal(early.Id, Assert.Single(plan.Lines).LotId);
        else Assert.Empty(plan.Lines);
    }

    [Fact]
    public void Nonurgent_loose_is_exhausted_before_opening_the_earliest_package()
    {
        var early = Lot("early", 2, 2, 31);
        var later = Lot("later", 2, 49, 60);
        var plan = LotPackagingService.PlanOpening(product, Mode, [later, early], today, 52, 0);
        var line = Assert.Single(plan.Lines);
        Assert.Equal(early.Id, line.LotId);
        Assert.Equal(1, line.PackageCount);
        Assert.Equal(0, plan.Shortage);
    }
}
