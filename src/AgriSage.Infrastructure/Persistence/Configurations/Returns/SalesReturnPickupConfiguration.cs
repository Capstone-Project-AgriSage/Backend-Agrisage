using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.Returns;

// sales_return_pickups (DATABASE_DESIGN §35.28): each time a delivery staff member is sent to collect a sales
// return's goods. Child of the SalesReturn aggregate; the status check comes from the enum convention.
internal sealed class SalesReturnPickupConfiguration : EntityConfiguration<SalesReturnPickup>
{
    protected override string TableName => "sales_return_pickups";

    protected override void ConfigureEntity(EntityTypeBuilder<SalesReturnPickup> builder)
    {
        builder.Property(pickup => pickup.Status).HasMaxLength(20);
        builder.Property(pickup => pickup.ContactName).HasMaxLength(SalesReturnPickup.MaxNameLength);
        builder.Property(pickup => pickup.ContactPhone).HasMaxLength(SalesReturnPickup.MaxPhoneLength);
        builder.Property(pickup => pickup.AddressLine).HasMaxLength(SalesReturnPickup.MaxAddressLineLength);
        builder.Property(pickup => pickup.Ward).HasMaxLength(SalesReturnPickup.MaxAreaLength);
        builder.Property(pickup => pickup.District).HasMaxLength(SalesReturnPickup.MaxAreaLength);
        builder.Property(pickup => pickup.Province).HasMaxLength(SalesReturnPickup.MaxAreaLength);
        builder.Property(pickup => pickup.Note).HasMaxLength(SalesReturnPickup.MaxNoteLength);
        builder.Property(pickup => pickup.ProofImageUrl).HasMaxLength(SalesReturnPickup.MaxProofUrlLength);
        builder.Property(pickup => pickup.FailureReason).HasMaxLength(SalesReturnPickup.MaxReasonLength);
        builder.Property(pickup => pickup.CancelReason).HasMaxLength(SalesReturnPickup.MaxReasonLength);
        builder.Ignore(pickup => pickup.IsOpen);

        builder.HasReference<SalesReturnPickup, Store>(pickup => pickup.StoreId);
        builder.HasReference<SalesReturnPickup, StoreMember>(pickup => pickup.AssignedToMemberId);
        builder.HasUserReference(pickup => pickup.CreatedBy);
        builder.HasUserReference(pickup => pickup.CancelledBy);

        builder.HasCheck("picked_up", "status <> 'PICKED_UP' OR (picked_up_at IS NOT NULL AND proof_image_url IS NOT NULL)");
        builder.HasCheck("failed", "status <> 'FAILED' OR (failed_at IS NOT NULL AND failure_reason IS NOT NULL)");
        builder.HasCheck("cancelled", "status <> 'CANCELLED' OR cancelled_at IS NOT NULL");

        // At most one open pickup per return; FAILED and CANCELLED rows stay as history.
        builder.HasIndex(pickup => pickup.SalesReturnId);
        builder.HasIndex(pickup => pickup.SalesReturnId, "ux_sales_return_pickups_open")
            .IsUnique()
            .HasFilter("status IN ('ASSIGNED', 'PICKED_UP') AND deleted_at IS NULL")
            .HasDatabaseName("ux_sales_return_pickups_open");
        builder.HasIndex(pickup => new { pickup.AssignedToMemberId, pickup.Status });
    }
}
