using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Deliveries.Entities;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.Debt;

// Table 49: debt_entries. Aggregate root for debt_entry_actions.
internal sealed class DebtEntryConfiguration : EntityConfiguration<DebtEntry>
{
    protected override string TableName => "debt_entries";

    protected override void ConfigureEntity(EntityTypeBuilder<DebtEntry> builder)
    {
        builder.Property(entry => entry.ProofFileUrl).HasMaxLength(1000);
        builder.Property(entry => entry.IsOpeningDebt).HasDbDefault(false);
        builder.HasCheck("manual_evidence", "NOT is_opening_debt OR (incurred_on IS NOT NULL AND proof_file_url IS NOT NULL)");
        builder.HasCheck("incurred_date", "incurred_on IS NULL OR incurred_on <= due_date");
        builder.Property(entry => entry.EntryNumber).HasMaxLength(50);
        builder.Property(entry => entry.SourceType).HasMaxLength(30);
        builder.Property(entry => entry.FulfillmentValue).IsMoney();
        builder.Property(entry => entry.PrepaymentAppliedAmount).IsMoney().HasDbDefault(0m);
        builder.Property(entry => entry.OriginalAmount).IsMoney();
        builder.Property(entry => entry.OutstandingAmount).IsMoney();
        builder.Property(entry => entry.Status).HasMaxLength(30);
        builder.Property(entry => entry.RolloverCount).HasDbDefault(0);
        builder.Property(entry => entry.DueBasis).IsJson();
        builder.Property(entry => entry.InterestAmount).IsMoney().HasDbDefault(0m);
        builder.Property(entry => entry.InterestOutstanding).IsMoney().HasDbDefault(0m);
        builder.Property(entry => entry.OverdueInterestAmount).IsMoney().HasDbDefault(0m);
        builder.Property(entry => entry.OverdueInterestOutstanding).IsMoney().HasDbDefault(0m);
        builder.Property(entry => entry.OverdueInterestCarry).HasDbDefault(0);
        builder.HasCheck("interest_carry", "overdue_interest_carry BETWEEN -1 AND 1");
        builder.Property(entry => entry.OverdueInterestExact).HasPrecision(20, 6).HasDbDefault(0m);
        builder.Property(entry => entry.DeferredInterest).HasPrecision(20, 6).HasDbDefault(0m);
        builder.Property(entry => entry.PlanType).HasMaxLength(20);
        builder.Property(entry => entry.InstallmentNumber).HasDbDefault(1);
        builder.Property(entry => entry.InstallmentCount).HasDbDefault(1);
        builder.Property(entry => entry.MonthlyInterestRate).HasPrecision(5, 2);
        builder.Property(entry => entry.OverdueMonthlyRate).HasPrecision(5, 2);
        builder.Ignore(entry => entry.PrincipalOutstanding);
        builder.Ignore(entry => entry.Terms);

        builder.HasReference<DebtEntry, DebtAccount>(entry => entry.DebtAccountId);
        builder.HasReference<DebtEntry, Order>(entry => entry.OrderId);
        builder.HasReference<DebtEntry, Delivery>(entry => entry.DeliveryId);
        builder.HasReference<DebtEntry, DeliveryAttempt>(entry => entry.DeliveryAttemptId);
        builder.HasReference<DebtEntry, StockMovement>(entry => entry.SourceStockMovementId);
        builder.HasReference<DebtEntry, CropSeason>(entry => entry.OriginCropSeasonId);
        builder.HasReference<DebtEntry, CropSeason>(entry => entry.CollectionCropSeasonId);
        builder.HasUserReference(entry => entry.CreatedBy);
        builder.HasMany(entry => entry.Actions).WithOne().HasForeignKey(action => action.DebtEntryId);

        builder.HasIndex(entry => entry.EntryNumber).IsUnique();
        builder.HasIndex(entry => new { entry.SourceStockMovementId, entry.InstallmentNumber }, "ux_debt_entries_fulfillment_source")
            .HasDatabaseName("ux_debt_entries_fulfillment_source").IsUnique()
            .HasFilter("source_stock_movement_id IS NOT NULL AND delivery_attempt_id IS NULL");
        builder.HasIndex(entry => new { entry.DeliveryAttemptId, entry.InstallmentNumber }, "ux_debt_entries_delivery_attempt")
            .IsUnique().HasFilter("delivery_attempt_id IS NOT NULL");
        builder.HasIndex(entry => new { entry.DebtAccountId, entry.Status, entry.DueDate });
        builder.HasIndex(entry => new { entry.Status, entry.DueDate });

        builder.HasCheck("fulfillment_value", "fulfillment_value >= 0");
        builder.HasCheck("prepayment_applied_amount", "prepayment_applied_amount >= 0");
        builder.HasCheck("original_amount", "original_amount >= 0");
        builder.HasCheck("outstanding_amount", "outstanding_amount >= 0");
        builder.HasCheck("prepayment_within_fulfillment", "prepayment_applied_amount <= fulfillment_value");
        builder.HasCheck("original_amount_formula", "original_amount = fulfillment_value - prepayment_applied_amount");
        // The unpaid principal never exceeds the original amount; interest comes on top of it.
        builder.HasCheck("outstanding_within_original",
            "outstanding_amount - interest_outstanding - overdue_interest_outstanding BETWEEN 0 AND original_amount");
        builder.HasCheck("interest_outstanding", "interest_outstanding BETWEEN 0 AND interest_amount");
        builder.HasCheck("overdue_interest_outstanding", "overdue_interest_outstanding BETWEEN 0 AND overdue_interest_amount");
        builder.HasCheck("installment", "installment_number BETWEEN 1 AND installment_count");
        builder.HasCheck("plan", "plan_type IS NULL OR (interest_free_months IS NOT NULL AND monthly_interest_rate IS NOT NULL "
            + "AND overdue_monthly_rate IS NOT NULL AND received_on IS NOT NULL AND interest_accrued_through IS NOT NULL)");
        builder.HasCheck("rollover_count", "rollover_count >= 0");
        builder.HasCheck(
            "source_references",
            "(source_type = 'DELIVERY' AND order_id IS NOT NULL AND delivery_id IS NOT NULL "
            + "AND source_stock_movement_id IS NOT NULL) "
            + "OR (source_type = 'PICKUP' AND order_id IS NOT NULL AND source_stock_movement_id IS NOT NULL) "
            + "OR source_type = 'MANUAL_ADJUSTMENT'");
    }
}
