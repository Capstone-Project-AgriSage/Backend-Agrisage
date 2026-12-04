using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Domain.Features.Suppliers.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.Inventory;

internal sealed class PurchasePlanConfiguration : EntityConfiguration<PurchasePlan>
{
    protected override string TableName => "purchase_plans";

    protected override void ConfigureEntity(EntityTypeBuilder<PurchasePlan> builder)
    {
        builder.Ignore(plan => plan.IsReceiving);
        builder.Property(plan => plan.Status).HasMaxLength(24);
        builder.Property(plan => plan.PlanNumber).HasMaxLength(50);
        builder.Property(plan => plan.Note).HasMaxLength(1000);
        builder.HasReference<PurchasePlan, Store>(plan => plan.StoreId);
        builder.HasReference<PurchasePlan, Supplier>(plan => plan.SupplierId);
        builder.HasReference<PurchasePlan, User>(plan => plan.CreatedBy);
        builder.HasMany(plan => plan.Lines).WithOne().HasForeignKey(line => line.PurchasePlanId);
        builder.HasIndex(plan => new { plan.StoreId, plan.Status, plan.ExpectedOn });
        builder.HasIndex(plan => new { plan.StoreId, plan.PlanNumber }).IsUnique();
        builder.HasCheck("status", "status IN ('DRAFT', 'COMMITTED', 'ORDERED', 'PARTIALLY_RECEIVED', 'COMPLETED', 'CANCELLED', 'PENDING_APPROVAL', 'REJECTED', 'CLOSED_SHORT')");
    }
}

internal sealed class PurchasePlanLineConfiguration : EntityConfiguration<PurchasePlanLine>
{
    protected override string TableName => "purchase_plan_lines";

    protected override void ConfigureEntity(EntityTypeBuilder<PurchasePlanLine> builder)
    {
        builder.HasReference<PurchasePlanLine, StoreProduct>(line => line.StoreProductId);
        builder.HasReference<PurchasePlanLine, ProductPackaging>(line => line.ProductPackagingId);
        builder.HasIndex(line => new { line.PurchasePlanId, line.StoreProductId }).IsUnique();
        builder.Property(line => line.EstimatedUnitCost).IsMoney();
        builder.HasCheck("estimated_unit_cost", "estimated_unit_cost >= 0");
        builder.HasCheck("quantities", "purchase_quantity > 0 AND conversion_to_base > 0 AND ordered_base_quantity > 0 AND received_base_quantity >= 0");
    }
}
