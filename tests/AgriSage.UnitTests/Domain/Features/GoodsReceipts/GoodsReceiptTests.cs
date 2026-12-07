using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.GoodsReceipts.Entities;
using AgriSage.Domain.Features.GoodsReceipts.Enums;
using AgriSage.Domain.Features.Products.Entities;
using static AgriSage.UnitTests.Domain.Features.Products.CatalogTestData;

namespace AgriSage.UnitTests.Domain.Features.GoodsReceipts;

public class GoodsReceiptTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid StaffId = Guid.NewGuid();

    private readonly StoreProduct _storeProduct;
    private readonly ProductPackaging _bottle;
    private readonly ProductPackaging _box;

    public GoodsReceiptTests()
    {
        var (product, bottle, box) = CreateProductWithPackagings();
        _storeProduct = CreateStoreProduct(product);
        _bottle = bottle;
        _box = box;
    }

    // One (fake) lot per active item, as the confirmation workflow supplies.
    private static Dictionary<Guid, Guid> LotsFor(GoodsReceipt receipt) =>
        receipt.Items.Where(i => !i.IsDeleted).ToDictionary(i => i.Id, _ => Guid.NewGuid());

    [Fact]
    public void Two_lots_record_100_received_95_accepted_and_5_rejected_but_value_only_accepted_goods()
    {
        var receipt = CreateReceipt();
        var first = receipt.AddItem(_storeProduct, _bottle, 60, 100m, "A", rejectedQuantity: 2, qualityNote: "Rách bao");
        var second = receipt.AddItem(_storeProduct, _bottle, 40, 100m, "B", rejectedQuantity: 3, qualityNote: "Ẩm mốc");
        Assert.Equal(100, receipt.Items.Sum(item => item.ReceivedQuantity));
        Assert.Equal(95, receipt.Items.Sum(item => item.AcceptedQuantity));
        Assert.Equal(5, receipt.Items.Sum(item => item.RejectedQuantity));
        Assert.Equal(58 * _bottle.ConversionToBase, first.BaseQuantity);
        Assert.Equal(37 * _bottle.ConversionToBase, second.BaseQuantity);
        Assert.Equal(9500m, receipt.TotalAmount);
        receipt.SubmitForApproval();
        receipt.Confirm(StaffId, Now, LotsFor(receipt));
        Assert.Throws<DomainException>(() => receipt.UpdateItem(first.Id, 60, 100, "A", null, null, null, 1));
    }

    [Fact]
    public void Handling_rejected_goods_never_changes_accepted_stock_or_value_and_cannot_repeat()
    {
        var receipt = CreateReceipt();
        var item = receipt.AddItem(_storeProduct, _bottle, 60, 100, rejectedQuantity: 2);
        Assert.Throws<DomainException>(() => receipt.ReturnRejected(item.Id, 1, false));
        receipt.SubmitForApproval(); receipt.Confirm(StaffId, Now, LotsFor(receipt));
        Assert.Throws<DomainException>(() => receipt.ReturnRejected(item.Id, 3, false));
        Assert.Throws<DomainException>(() => receipt.ReturnRejected(item.Id, 0, false));
        receipt.ReturnRejected(item.Id, 1, false);
        Assert.Equal(1, item.PendingRejectedQuantity);
        Assert.Equal(0, item.ReplacementRequestedQuantity);
        receipt.ReturnRejected(item.Id, 1, true);
        Assert.Equal(0, item.PendingRejectedQuantity);
        Assert.Equal(2, item.ReturnedRejectedQuantity);
        Assert.Equal(1, item.ReplacementRequestedQuantity);
        Assert.Equal(58, item.AcceptedQuantity);
        Assert.Equal(58 * _bottle.ConversionToBase, item.BaseQuantity);
        Assert.Equal(5800m, receipt.TotalAmount);
        Assert.Throws<DomainException>(() => receipt.ReturnRejected(item.Id, 1, true));
    }

    [Fact]
    public void All_rejected_items_have_no_inventory_value_and_need_no_inventory_lot()
    {
        var receipt = CreateReceipt();
        var line = receipt.AddItem(_storeProduct, _bottle, 5, 100m, rejectedQuantity: 5);
        Assert.Equal(0, line.BaseQuantity);
        Assert.Equal(0, receipt.TotalAmount);
        receipt.SubmitForApproval();
        receipt.Confirm(StaffId, Now, new Dictionary<Guid, Guid>());
        Assert.Null(line.InventoryLotId);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(61)]
    public void Rejected_quantity_cannot_be_negative_or_exceed_delivery(long rejected)
    {
        Assert.Throws<DomainException>(() => CreateReceipt().AddItem(_storeProduct, _bottle, 60, 100m, rejectedQuantity: rejected));
    }

    [Fact]
    public void Vietnam_received_time_keeps_its_instant_and_is_stored_as_utc_on_create_and_edit()
    {
        var local = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.FromHours(7));
        var supplier = Guid.NewGuid();
        var receipt = new GoodsReceipt(Guid.NewGuid(), supplier, "GR-TIME", local, StaffId, GoodsReceiptSourceType.ExcelTemplate);
        Assert.Equal(local, receipt.ReceivedAt);
        Assert.Equal(TimeSpan.Zero, receipt.ReceivedAt.Offset);
        receipt.UpdateHeader(supplier, null, null, local.AddHours(1), StaffId, null);
        Assert.Equal(local.AddHours(1), receipt.ReceivedAt);
        Assert.Equal(TimeSpan.Zero, receipt.ReceivedAt.Offset);
    }

    [Fact]
    public void Confirm_assigns_the_lot_of_every_item()
    {
        var receipt = CreateReceipt();
        var first = receipt.AddItem(_storeProduct, _box, 1, 100m);
        var second = receipt.AddItem(_storeProduct, _bottle, 2, 10m);
        var lots = LotsFor(receipt);

        receipt.SubmitForApproval();
        receipt.Confirm(StaffId, Now, lots);

        Assert.Equal(lots[first.Id], first.InventoryLotId);
        Assert.Equal(lots[second.Id], second.InventoryLotId);
    }

    [Fact]
    public void Confirm_rejects_a_missing_or_unknown_lot_assignment_without_changing_anything()
    {
        var receipt = CreateReceipt();
        var item = receipt.AddItem(_storeProduct, _box, 1, 100m);
        receipt.AddItem(_storeProduct, _bottle, 2, 10m);
        receipt.SubmitForApproval();

        Assert.Throws<DomainException>(() => receipt.Confirm(StaffId, Now, new Dictionary<Guid, Guid> { [item.Id] = Guid.NewGuid() }));
        Assert.Throws<DomainException>(() => receipt.Confirm(StaffId, Now, new Dictionary<Guid, Guid>()));
        var withUnknown = LotsFor(receipt);
        withUnknown[Guid.NewGuid()] = Guid.NewGuid();
        Assert.Throws<DomainException>(() => receipt.Confirm(StaffId, Now, withUnknown));

        Assert.Equal(GoodsReceiptStatus.PendingApproval, receipt.Status);
        Assert.Null(item.InventoryLotId);
        Assert.Null(receipt.ConfirmedBy);
    }

    [Fact]
    public void Removed_items_need_no_lot()
    {
        var receipt = CreateReceipt();
        var kept = receipt.AddItem(_storeProduct, _box, 1, 100m);
        var removed = receipt.AddItem(_storeProduct, _bottle, 2, 10m);
        receipt.RemoveItem(removed.Id, StaffId, Now);

        receipt.SubmitForApproval();
        receipt.Confirm(StaffId, Now, new Dictionary<Guid, Guid> { [kept.Id] = Guid.NewGuid() });

        Assert.NotNull(kept.InventoryLotId);
        Assert.Null(removed.InventoryLotId);
    }

    private static GoodsReceipt CreateReceipt() =>
        new(Guid.NewGuid(), Guid.NewGuid(), "GR-0001", Now, StaffId, GoodsReceiptSourceType.Manual);

    [Fact]
    public void New_receipt_is_draft_with_zero_totals()
    {
        var receipt = CreateReceipt();

        Assert.Equal(GoodsReceiptStatus.Draft, receipt.Status);
        Assert.Equal(0m, receipt.SubtotalAmount);
        Assert.Equal(0m, receipt.TotalAmount);
    }

    [Fact]
    public void AddItem_snapshots_conversion_and_calculates_base_values()
    {
        var receipt = CreateReceipt();

        var item = receipt.AddItem(_storeProduct, _box, receivedQuantity: 2, purchaseUnitCost: 120_000m, "LOT-A");

        Assert.Equal(6, item.ConversionToBaseSnapshot);
        Assert.Equal(12, item.BaseQuantity);
        Assert.Equal(20_000m, item.BaseUnitCost);
        Assert.Equal(240_000m, item.LineTotalAmount);
        Assert.Null(item.InventoryLotId);
        Assert.Equal(240_000m, receipt.SubtotalAmount);
        Assert.Equal(240_000m, receipt.TotalAmount);
    }

    [Fact]
    public void Base_unit_cost_is_rounded_away_from_zero_to_6_decimals()
    {
        var receipt = CreateReceipt();

        var boxItem = receipt.AddItem(_storeProduct, _box, receivedQuantity: 1, purchaseUnitCost: 100m);

        Assert.Equal(16.666667m, boxItem.BaseUnitCost);
    }

    [Fact]
    public void Purchase_cost_with_more_than_2_decimals_is_rejected_not_rounded()
    {
        var receipt = CreateReceipt();

        Assert.Throws<DomainException>(() => receipt.AddItem(_storeProduct, _bottle, 5, 0.005m));
        Assert.Empty(receipt.Items);
    }

    [Fact]
    public void Item_cannot_be_soft_deleted_directly_bypassing_the_receipt()
    {
        var receipt = CreateReceipt();
        var item = receipt.AddItem(_storeProduct, _box, 1, 100m);
        receipt.SubmitForApproval();
        receipt.Confirm(StaffId, Now, LotsFor(receipt));

        Assert.Throws<DomainException>(() => item.MarkDeleted(StaffId, Now));
        Assert.False(item.IsDeleted);
        Assert.Equal(100m, receipt.TotalAmount);
    }

    [Fact]
    public void Totals_follow_item_updates_and_removals()
    {
        var receipt = CreateReceipt();
        var boxItem = receipt.AddItem(_storeProduct, _box, 2, 120_000m);
        var bottleItem = receipt.AddItem(_storeProduct, _bottle, 5, 25_000m);
        Assert.Equal(365_000m, receipt.TotalAmount);

        receipt.UpdateItem(boxItem.Id, 3, 120_000m, "LOT-A", null, new DateOnly(2027, 12, 31), null);
        Assert.Equal(18, boxItem.BaseQuantity);
        Assert.Equal(485_000m, receipt.TotalAmount);

        receipt.RemoveItem(bottleItem.Id, StaffId, Now);
        Assert.True(bottleItem.IsDeleted);
        Assert.Equal(360_000m, receipt.SubtotalAmount);
        Assert.Equal(360_000m, receipt.TotalAmount);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(-1, 100)]
    [InlineData(1, -0.01)]
    public void AddItem_rejects_invalid_quantity_or_cost(long receivedQuantity, double purchaseUnitCost)
    {
        var receipt = CreateReceipt();

        Assert.Throws<DomainException>(() =>
            receipt.AddItem(_storeProduct, _box, receivedQuantity, (decimal)purchaseUnitCost));
        Assert.Empty(receipt.Items);
    }

    [Fact]
    public void AddItem_rejects_packaging_of_another_product()
    {
        var receipt = CreateReceipt();
        var (_, _, otherBox) = CreateProductWithPackagings("SKU-OTHER");

        Assert.Throws<DomainException>(() => receipt.AddItem(_storeProduct, otherBox, 1, 100m));
    }

    [Fact]
    public void Confirm_requires_at_least_one_item()
    {
        var receipt = CreateReceipt();
        var item = receipt.AddItem(_storeProduct, _box, 1, 100m);
        receipt.RemoveItem(item.Id, StaffId, Now);

        Assert.Throws<DomainException>(() => receipt.SubmitForApproval());
        Assert.Equal(GoodsReceiptStatus.Draft, receipt.Status);
    }

    [Fact]
    public void Confirm_records_actor_and_time()
    {
        var receipt = CreateReceipt();
        receipt.AddItem(_storeProduct, _box, 1, 100m);

        receipt.SubmitForApproval();
        receipt.Confirm(StaffId, Now, LotsFor(receipt));

        Assert.Equal(GoodsReceiptStatus.Confirmed, receipt.Status);
        Assert.Equal(StaffId, receipt.ConfirmedBy);
        Assert.Equal(Now, receipt.ConfirmedAt);
    }

    [Fact]
    public void Confirmed_receipt_is_immutable()
    {
        var receipt = CreateReceipt();
        var item = receipt.AddItem(_storeProduct, _box, 1, 100m);
        receipt.SubmitForApproval();
        receipt.Confirm(StaffId, Now, LotsFor(receipt));

        Assert.Throws<DomainException>(() => receipt.AddItem(_storeProduct, _box, 1, 100m));
        Assert.Throws<DomainException>(() => receipt.UpdateItem(item.Id, 5, 100m, null, null, null, null));
        Assert.Throws<DomainException>(() => receipt.RemoveItem(item.Id, StaffId, Now));
        Assert.Throws<DomainException>(() => receipt.UpdateHeader(Guid.NewGuid(), "INV-1", null, Now, StaffId, null));
        Assert.Throws<DomainException>(() => receipt.Confirm(StaffId, Now, LotsFor(receipt)));
        Assert.Throws<DomainException>(() => receipt.Cancel(StaffId, Now, "Wrong supplier"));
        Assert.Throws<DomainException>(() => receipt.MarkDeleted(StaffId, Now));

        Assert.Equal(1, item.ReceivedQuantity);
        Assert.Equal(100m, receipt.TotalAmount);
        Assert.False(receipt.IsDeleted);
    }

    [Fact]
    public void Draft_receipt_can_be_cancelled_and_then_no_longer_changed()
    {
        var receipt = CreateReceipt();

        receipt.Cancel(StaffId, Now, "Duplicate entry");

        Assert.Equal(GoodsReceiptStatus.Cancelled, receipt.Status);
        Assert.Equal(StaffId, receipt.CancelledBy);
        Assert.Equal("Duplicate entry", receipt.CancelReason);
        Assert.Throws<DomainException>(() => receipt.AddItem(_storeProduct, _box, 1, 100m));
        Assert.Throws<DomainException>(() => receipt.Confirm(StaffId, Now, LotsFor(receipt)));
    }

    [Fact]
    public void Draft_receipt_can_be_soft_deleted()
    {
        var receipt = CreateReceipt();

        receipt.MarkDeleted(StaffId, Now);

        Assert.True(receipt.IsDeleted);
    }
}
