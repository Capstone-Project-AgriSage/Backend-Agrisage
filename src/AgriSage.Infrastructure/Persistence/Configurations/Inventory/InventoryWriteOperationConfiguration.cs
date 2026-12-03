using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.Inventory;

internal sealed class InventoryWriteOperationConfiguration : EntityConfiguration<InventoryWriteOperation>
{
    protected override string TableName => "inventory_write_operations";

    protected override void ConfigureEntity(EntityTypeBuilder<InventoryWriteOperation> builder)
    {
        builder.Property(operation => operation.Operation).HasMaxLength(32);
        builder.Property(operation => operation.RequestHash).HasMaxLength(64);
        builder.HasReference<InventoryWriteOperation, Store>(operation => operation.StoreId);
        builder.HasReference<InventoryWriteOperation, User>(operation => operation.ActorId);
        builder.HasIndex(operation => new { operation.StoreId, operation.ActorId, operation.Operation, operation.RequestKey })
            .IsUnique();
    }
}
