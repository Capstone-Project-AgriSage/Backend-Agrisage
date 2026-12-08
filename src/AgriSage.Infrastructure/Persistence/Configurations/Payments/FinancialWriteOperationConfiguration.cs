using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.Payments;

internal sealed class FinancialWriteOperationConfiguration : EntityConfiguration<FinancialWriteOperation>
{
    protected override string TableName => "financial_write_operations";

    protected override void ConfigureEntity(EntityTypeBuilder<FinancialWriteOperation> builder)
    {
        builder.Property(operation => operation.Operation).HasMaxLength(32);
        builder.Property(operation => operation.RequestHash).HasMaxLength(64);
        builder.HasReference<FinancialWriteOperation, Store>(operation => operation.StoreId);
        builder.HasReference<FinancialWriteOperation, User>(operation => operation.ActorId);
        builder.HasIndex(operation => new { operation.StoreId, operation.Operation, operation.RequestKey })
            .IsUnique();
    }
}
