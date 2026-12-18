using AgriSage.Domain.Features.GoodsReceipts.Entities;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.GoodsReceipts;

// Table 23: goods_receipt_items. inventory_lot_id stays NULL until the receipt is confirmed.
internal sealed class GoodsReceiptItemConfiguration : EntityConfiguration<GoodsReceiptItem>
{
    protected override string TableName => "goods_receipt_items";

    protected override void ConfigureEntity(EntityTypeBuilder<GoodsReceiptItem> builder)
    {
        builder.Property(item => item.PurchaseUnitCost).IsMoney();
        builder.Property(item => item.BaseUnitCost).IsUnitCost();
        builder.Property(item => item.LineTotalAmount).IsMoney();
        builder.Property(item => item.SupplierLotNumber).HasMaxLength(100);
        builder.Property(item => item.Note).HasMaxLength(500);
        builder.Property(item => item.RejectedQuantity).HasDefaultValue(0L);
        builder.Property(item => item.QualityNote).HasMaxLength(500);
        builder.Ignore(item => item.AcceptedQuantity);
        builder.Property(item => item.ReturnedRejectedQuantity).HasDefaultValue(0L);
        builder.Property(item => item.ReplacementRequestedQuantity).HasDefaultValue(0L);
        builder.Ignore(item => item.PendingRejectedQuantity);

        builder.HasOne(item => item.StoreProduct).WithMany().HasForeignKey(item => item.StoreProductId);
        builder.HasOne(item => item.ProductPackaging).WithMany().HasForeignKey(item => item.ProductPackagingId);
        builder.HasReference<GoodsReceiptItem, InventoryLot>(item => item.InventoryLotId);

        builder.HasCheck("received_quantity", "received_quantity > 0");
        builder.HasCheck("rejected_quantity", "rejected_quantity >= 0 AND rejected_quantity <= received_quantity");
        builder.HasCheck("returned_rejected_quantity", "returned_rejected_quantity >= 0 AND returned_rejected_quantity <= rejected_quantity");
        builder.HasCheck("replacement_requested_quantity", "replacement_requested_quantity >= 0 AND replacement_requested_quantity <= returned_rejected_quantity");
        builder.HasCheck("conversion_to_base_snapshot", "conversion_to_base_snapshot > 0");
        builder.HasCheck("purchase_unit_cost", "purchase_unit_cost >= 0");
        builder.HasCheck("base_unit_cost", "base_unit_cost >= 0");
        builder.HasCheck("line_total_amount", "line_total_amount >= 0");
    }
}
