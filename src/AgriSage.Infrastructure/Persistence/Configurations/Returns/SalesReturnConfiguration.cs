using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.Returns;

// Table 52: sales_returns. Aggregate root for sales_return_items, refunds and sales_return_pickups.
internal sealed class SalesReturnConfiguration : EntityConfiguration<SalesReturn>
{
    protected override string TableName => "sales_returns";

    protected override void ConfigureEntity(EntityTypeBuilder<SalesReturn> builder)
    {
        builder.Property(salesReturn => salesReturn.ReturnNumber).HasMaxLength(50);
        builder.Property(salesReturn => salesReturn.Status).HasMaxLength(30);
        builder.Property(salesReturn => salesReturn.ReasonSummary).HasMaxLength(1000);
        builder.Property(salesReturn => salesReturn.CancelReason).HasMaxLength(1000);
        builder.Property(salesReturn => salesReturn.TotalReturnAmount).IsMoney().HasDbDefault(0m);
        builder.Property(salesReturn => salesReturn.TotalRefundAmount).IsMoney().HasDbDefault(0m);
        builder.Property(salesReturn => salesReturn.TotalDebtAdjustment).IsMoney().HasDbDefault(0m);
        builder.Property(salesReturn => salesReturn.Note).HasMaxLength(1000);
        builder.Property(salesReturn => salesReturn.EvidenceImageUrl).HasMaxLength(SalesReturnPickup.MaxProofUrlLength);
        builder.Property(r => r.CollectionMethod).HasMaxLength(30).HasDbDefault("STORE_DROP_OFF");
        builder.Property(r => r.PickupRecipientName).HasMaxLength(150);
        builder.Property(r => r.PickupRecipientPhone).HasMaxLength(20);
        builder.Property(r => r.PickupAddressLine).HasMaxLength(500);
        builder.Property(r => r.PickupProvince).HasMaxLength(150);
        builder.Property(r => r.PickupWard).HasMaxLength(150);
        builder.Property(r => r.PickupDistrict).HasMaxLength(150);
        builder.Property(r => r.PickupLatitude).IsCoordinate();
        builder.Property(r => r.PickupLongitude).IsCoordinate();
        builder.HasReference<SalesReturn, StoreMember>(r => r.PickupAssignedStoreMemberId);
        builder.HasUserReference(r => r.PickupAssignedBy);
        builder.HasCheck("collection_method", "collection_method IN ('STORE_DROP_OFF', 'STAFF_PICKUP')");
        builder.HasCheck("pickup_address", "(collection_method = 'STAFF_PICKUP' AND "
            + "NULLIF(btrim(pickup_recipient_name), '') IS NOT NULL AND NULLIF(btrim(pickup_recipient_phone), '') IS NOT NULL "
            + "AND NULLIF(btrim(pickup_address_line), '') IS NOT NULL AND NULLIF(btrim(pickup_province), '') IS NOT NULL) "
            + "OR (collection_method = 'STORE_DROP_OFF' AND pickup_recipient_name IS NULL AND pickup_recipient_phone IS NULL "
            + "AND pickup_address_line IS NULL AND pickup_province IS NULL AND pickup_ward IS NULL AND pickup_district IS NULL "
            + "AND pickup_latitude IS NULL AND pickup_longitude IS NULL AND pickup_assigned_store_member_id IS NULL)");
        builder.HasCheck("pickup_assignment", "(pickup_assigned_store_member_id IS NULL AND pickup_assigned_by IS NULL AND pickup_assigned_at IS NULL) "
            + "OR (pickup_assigned_store_member_id IS NOT NULL AND pickup_assigned_by IS NOT NULL AND pickup_assigned_at IS NOT NULL)");

        builder.HasReference<SalesReturn, Store>(salesReturn => salesReturn.StoreId);
        builder.HasReference<SalesReturn, Order>(salesReturn => salesReturn.OrderId);
        builder.HasOne(salesReturn => salesReturn.FarmerProfile).WithMany().HasForeignKey(salesReturn => salesReturn.FarmerProfileId);
        builder.HasUserReference(salesReturn => salesReturn.RequestedBy);
        builder.HasUserReference(salesReturn => salesReturn.ApprovedBy);
        builder.HasUserReference(salesReturn => salesReturn.ReceivedBy);
        builder.HasUserReference(salesReturn => salesReturn.InspectedBy);
        builder.HasUserReference(salesReturn => salesReturn.CancelledBy);
        builder.HasMany(salesReturn => salesReturn.Items).WithOne().HasForeignKey(item => item.SalesReturnId);
        builder.HasMany(salesReturn => salesReturn.Refunds).WithOne().HasForeignKey(refund => refund.SalesReturnId);
        builder.HasMany(salesReturn => salesReturn.Pickups).WithOne().HasForeignKey(pickup => pickup.SalesReturnId);
        builder.Ignore(salesReturn => salesReturn.OpenPickup);

        builder.HasIndex(salesReturn => new { salesReturn.StoreId, salesReturn.ReturnNumber }).IsUnique();
        builder.HasIndex(salesReturn => new { salesReturn.OrderId, salesReturn.RequestedAt }).IsDescending(false, true);
        builder.HasIndex(salesReturn => new { salesReturn.Status, salesReturn.RequestedAt }).IsDescending(false, true);
        builder.HasIndex(salesReturn => new { salesReturn.FarmerProfileId, salesReturn.RequestedAt }).IsDescending(false, true);

        builder.HasCheck("total_return_amount", "total_return_amount >= 0");
        builder.HasCheck("total_refund_amount", "total_refund_amount >= 0");
        builder.HasCheck("total_debt_adjustment", "total_debt_adjustment >= 0");
    }
}
