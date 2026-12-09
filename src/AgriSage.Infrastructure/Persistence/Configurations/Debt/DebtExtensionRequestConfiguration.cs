using AgriSage.Domain.Features.Customers.Entities;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.Debt;

internal sealed class DebtExtensionRequestConfiguration : EntityConfiguration<DebtExtensionRequest>
{
    protected override string TableName => "debt_extension_requests";

    protected override void ConfigureEntity(EntityTypeBuilder<DebtExtensionRequest> builder)
    {
        builder.Property(request => request.ReasonCode).HasMaxLength(30);
        builder.Property(request => request.Note).HasMaxLength(500);
        builder.Property(request => request.Status).HasMaxLength(20);
        builder.Property(request => request.DecisionNote).HasMaxLength(500);

        builder.HasReference<DebtExtensionRequest, Store>(request => request.StoreId);
        builder.HasReference<DebtExtensionRequest, DebtEntry>(request => request.DebtEntryId);
        builder.HasReference<DebtExtensionRequest, FarmerProfile>(request => request.FarmerProfileId);
        builder.HasUserReference(request => request.RequestedBy);
        builder.HasUserReference(request => request.DecidedBy);

        // One open request per debt entry; answered ones stay as history.
        builder.HasIndex(request => request.DebtEntryId, "ux_debt_extension_requests_pending").IsUnique().HasFilter("status = 'PENDING'");
        builder.HasIndex(request => new { request.StoreId, request.Status, request.RequestedAt });
        builder.HasIndex(request => new { request.FarmerProfileId, request.RequestedAt });
    }
}
