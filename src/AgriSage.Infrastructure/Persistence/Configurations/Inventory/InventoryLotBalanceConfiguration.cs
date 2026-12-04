using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.Inventory;

// Table 25: inventory_lot_balances. `version` is mapped; its concurrency-token behavior is AGRI-13.
internal sealed class InventoryLotBalanceConfiguration : EntityConfiguration<InventoryLotBalance>
{
    protected override string TableName => "inventory_lot_balances";

    protected override void ConfigureEntity(EntityTypeBuilder<InventoryLotBalance> builder)
    {
        builder.Property(balance => balance.QuantityOnHand).HasDbDefault(0L);
        builder.Property(balance => balance.QuantityReserved).HasDbDefault(0L);
        builder.Property(balance => balance.TotalCostValue).IsUnitCost().HasDbDefault(0m);
        builder.Property(balance => balance.Version).HasDbDefault(0L);
        builder.Property(balance => balance.WholeReservedBaseQuantity).HasDbDefault(0L);
        builder.HasReference<InventoryLotBalance, ProductPackaging>(balance => balance.StockPackagingId);

        builder.Ignore(balance => balance.AvailableQuantity);
        builder.Ignore(balance => balance.AverageUnitCost);
        builder.Ignore(balance => balance.PackagingConfirmed);
        builder.Ignore(balance => balance.AvailableWholeBaseQuantity);
        builder.Ignore(balance => balance.AvailableLooseBaseQuantity);

        builder.HasIndex(balance => balance.InventoryLotId).IsUnique();

        builder.HasCheck("quantity_on_hand", "quantity_on_hand >= 0");
        builder.HasCheck("quantity_reserved", "quantity_reserved >= 0");
        builder.HasCheck("reserved_within_on_hand", "quantity_reserved <= quantity_on_hand");
        builder.HasCheck("total_cost_value", "total_cost_value >= 0");
        builder.HasCheck("zero_quantity_zero_cost", "quantity_on_hand > 0 OR total_cost_value = 0");
        builder.HasCheck("packaging_identity", "(stock_packaging_id IS NULL AND stock_packaging_conversion IS NULL) OR (stock_packaging_id IS NOT NULL AND stock_packaging_conversion IS NOT NULL AND stock_packaging_conversion > 1)");
        builder.HasCheck("packaging_counts", "(whole_package_count IS NULL AND loose_base_quantity IS NULL) OR (stock_packaging_id IS NOT NULL AND whole_package_count >= 0 AND loose_base_quantity >= 0 AND whole_package_count::numeric * stock_packaging_conversion + loose_base_quantity = quantity_on_hand)");
        builder.HasCheck("packaging_counts_together", "(whole_package_count IS NULL) = (loose_base_quantity IS NULL)");
        builder.HasCheck("packaging_reservation", "whole_reserved_base_quantity >= 0 AND whole_reserved_base_quantity <= quantity_reserved AND (whole_package_count IS NULL OR (whole_reserved_base_quantity <= whole_package_count::numeric * stock_packaging_conversion AND quantity_reserved - whole_reserved_base_quantity <= loose_base_quantity))");
        builder.HasCheck("whole_reservation_multiple", "whole_reserved_base_quantity = 0 OR (stock_packaging_conversion IS NOT NULL AND stock_packaging_conversion > 1 AND whole_reserved_base_quantity % stock_packaging_conversion = 0)");
    }
}
