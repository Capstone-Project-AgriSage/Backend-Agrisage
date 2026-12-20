using AgriSage.Domain.Features.Customers.Entities;
using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Pricing.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using System.Text.Json;
using AgriSage.Domain.Features.Debt;

namespace AgriSage.Infrastructure.Persistence.Configurations.Orders;

// Table 34: orders. Aggregate root for order_items. `version` is mapped; its concurrency behavior is AGRI-13.
internal sealed class OrderConfiguration : EntityConfiguration<Order>
{
    protected override string TableName => "orders";

    protected override void ConfigureEntity(EntityTypeBuilder<Order> builder)
    {
        builder.Property(x => x.AcceptedSchedule).HasColumnType("jsonb").HasConversion(
            value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
            json => JsonSerializer.Deserialize<CreditScheduleRules>(json, (JsonSerializerOptions?)null));
        builder.Property(order => order.OrderNumber).HasMaxLength(50);
        builder.Property(order => order.Source).HasMaxLength(30);
        builder.Property(order => order.CustomerType).HasMaxLength(20);
        builder.Property(order => order.CustomerNameSnapshot).HasMaxLength(150);
        builder.Property(order => order.CustomerPhoneSnapshot).HasMaxLength(20);
        builder.Property(order => order.SettlementType).HasMaxLength(20);
        builder.Property(order => order.CreditPlan).HasMaxLength(20);
        builder.Property(order => order.CreditMonthlyRate).HasPrecision(5, 2);
        builder.Property(order => order.CreditOverdueMonthlyRate).HasPrecision(5, 2);
        builder.Ignore(order => order.AcceptedCreditTerms);
        builder.Property(order => order.FulfillmentType).HasMaxLength(20);
        builder.Property(order => order.RecipientNameSnapshot).HasMaxLength(150);
        builder.Property(order => order.RecipientPhoneSnapshot).HasMaxLength(20);
        builder.Property(order => order.DeliveryAddressLine).HasMaxLength(500);
        builder.Property(order => order.DeliveryWard).HasMaxLength(150);
        builder.Property(order => order.DeliveryDistrict).HasMaxLength(150);
        builder.Property(order => order.DeliveryProvince).HasMaxLength(150);
        builder.Property(order => order.DeliveryLatitude).IsCoordinate();
        builder.Property(order => order.DeliveryLongitude).IsCoordinate();
        builder.Property(order => order.Status).HasMaxLength(40);
        builder.Property(order => order.SubtotalAmount).IsMoney().HasDbDefault(0m);
        builder.Property(order => order.TotalAmount).IsMoney().HasDbDefault(0m);
        builder.Property(order => order.Note).HasMaxLength(1000);
        builder.Property(order => order.CancelReason).HasMaxLength(1000);
        builder.Property(order => order.Version).HasDbDefault(0L);

        builder.HasReference<Order, Store>(order => order.StoreId);
        builder.HasOne(order => order.FarmerProfile).WithMany().HasForeignKey(order => order.FarmerProfileId);
        builder.HasReference<Order, CustomerGroup>(order => order.CustomerGroupIdSnapshot);
        builder.HasReference<Order, PriceList>(order => order.PriceListIdSnapshot);
        builder.HasReference<Order, AgriSage.Domain.Features.Debt.Entities.CropSeason>(order => order.CropSeasonId);
        builder.HasReference<Order, UserAddress>(order => order.SourceAddressId);
        builder.HasUserReference(order => order.CreatedBy);
        builder.HasUserReference(order => order.CreditTermsAcceptedBy);
        builder.Property(order => order.OverdueCreditReason).HasMaxLength(1000);
        builder.Ignore(order => order.OverdueCreditAllowed);
        builder.HasUserReference(order => order.OverdueCreditAllowedBy);
        builder.HasCheck("overdue_credit_allowed", "(overdue_credit_allowed_at IS NULL AND overdue_credit_allowed_by IS NULL "
            + "AND overdue_credit_reason IS NULL) OR (settlement_type = 'CREDIT' AND overdue_credit_allowed_at IS NOT NULL "
            + "AND overdue_credit_allowed_by IS NOT NULL AND overdue_credit_reason IS NOT NULL)");
        builder.HasCheck("credit_terms", "credit_plan IS NULL OR (settlement_type = 'CREDIT' AND credit_installments IS NOT NULL "
            + "AND credit_interest_free_months IS NOT NULL AND credit_monthly_rate IS NOT NULL AND credit_overdue_monthly_rate IS NOT NULL "
            + "AND credit_terms_accepted_at IS NOT NULL AND credit_terms_accepted_by IS NOT NULL)");
        builder.HasUserReference(order => order.ConfirmedBy);
        builder.HasUserReference(order => order.PickupCompletedBy);
        builder.HasUserReference(order => order.CancelledBy);
        builder.HasMany(order => order.Items).WithOne().HasForeignKey(item => item.OrderId);
        builder.HasMany(order => order.CancellationRefunds).WithOne().HasForeignKey(refund => refund.OrderId);

        builder.HasIndex(order => new { order.StoreId, order.OrderNumber }).IsUnique();
        builder.HasIndex(order => new { order.StoreId, order.CreatedAt }).IsDescending(false, true);
        builder.HasIndex(order => new { order.FarmerProfileId, order.CreatedAt }).IsDescending(false, true);
        builder.HasIndex(order => new { order.Status, order.CreatedAt }).IsDescending(false, true);
        builder.HasIndex(order => new { order.FulfillmentType, order.Status });
        builder.HasIndex(order => new { order.SettlementType, order.Status });

        builder.HasCheck("subtotal_amount", "subtotal_amount >= 0");
        builder.HasCheck("total_amount", "total_amount >= 0");
        builder.HasCheck("credit_term_days_snapshot", "credit_term_days_snapshot IS NULL OR credit_term_days_snapshot >= 0");
        builder.HasCheck("crop_season_credit_only", "crop_season_id IS NULL OR settlement_type = 'CREDIT'");
        builder.HasCheck("cod_delivery_only", "settlement_type <> 'COD' OR fulfillment_type = 'DELIVERY'");
        // Registered orders require a farmer profile; walk-in orders support full payment or delivery COD.
        builder.HasCheck(
            "customer_settlement",
            "(customer_type = 'REGISTERED' AND farmer_profile_id IS NOT NULL) "
            + "OR (customer_type = 'WALK_IN' AND farmer_profile_id IS NULL AND settlement_type IN ('FULL_PAYMENT', 'COD'))");
    }
}
