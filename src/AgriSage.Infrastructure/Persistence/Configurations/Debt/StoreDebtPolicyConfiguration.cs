using System.Text.Json;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using AgriSage.Domain.Features.Debt;

namespace AgriSage.Infrastructure.Persistence.Configurations.Debt;

// store_debt_policies (F3.9): one row per store with the owner's debt settings and the documented defaults.
internal sealed class StoreDebtPolicyConfiguration : EntityConfiguration<StoreDebtPolicy>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected override string TableName => "store_debt_policies";

    protected override void ConfigureEntity(EntityTypeBuilder<StoreDebtPolicy> builder)
    {
        builder.Property(x => x.ScheduleRules).HasColumnType("jsonb").HasConversion(
            value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
            json => JsonSerializer.Deserialize<CreditScheduleRules>(json, (JsonSerializerOptions?)null));
        builder.Property(policy => policy.DefaultGraceDays).HasDbDefault(30);
        // {"n2":-7,"n4":14,"n5":30} as in the policy document.
        builder.Property(policy => policy.ReminderOffsets).IsJson()
            .HasConversion(value => JsonSerializer.Serialize(value, Json),
                value => JsonSerializer.Deserialize<DebtReminderOffsets>(value, Json)!);
        builder.Property(policy => policy.StaffRolloverLimit).HasDbDefault(1);
        builder.Property(policy => policy.OwnerReviewAfterRollovers).HasDbDefault(2);
        builder.Property(policy => policy.OnTimeSeasonsForLimitRaise).HasDbDefault(2);
        builder.Property(policy => policy.MaxTotalExtensionDays).HasDbDefault(365);
        builder.Property(policy => policy.MonthlyInterestRate).HasPrecision(5, 2).HasDbDefault(1m);
        builder.Property(policy => policy.OverdueMonthlyRate).HasPrecision(5, 2).HasDbDefault(1.5m);
        builder.Property(policy => policy.OverdueCreditBlockDays).HasDbDefault(StoreDebtPolicy.DefaultOverdueCreditBlockDays);
        builder.Property(policy => policy.Version).HasDbDefault(0L);

        builder.HasReference<StoreDebtPolicy, Store>(policy => policy.StoreId);
        builder.HasIndex(policy => policy.StoreId, "ux_store_debt_policies_store_id")
            .HasDatabaseName("ux_store_debt_policies_store_id").IsUnique().HasFilter("deleted_at IS NULL");

        builder.Property(p => p.DefaultFreeMonths).HasDefaultValue(1).HasSentinel(-1);
        builder.HasCheck("default_free_months", "default_free_months BETWEEN 0 AND 3");
        builder.HasCheck("interest_rates", "monthly_interest_rate BETWEEN 0 AND 1.64 AND overdue_monthly_rate BETWEEN 0 AND 1.64");
        builder.HasCheck("overdue_credit_block_days", "overdue_credit_block_days BETWEEN 0 AND 365");
        builder.HasCheck("default_grace_days", "default_grace_days BETWEEN 0 AND 365");
        builder.HasCheck("staff_rollover_limit", "staff_rollover_limit >= 0");
        builder.HasCheck("owner_review_after_rollovers", "owner_review_after_rollovers >= staff_rollover_limit");
        builder.HasCheck("on_time_seasons_for_limit_raise", "on_time_seasons_for_limit_raise >= 1");
        builder.HasCheck("max_credit_term_days", "max_credit_term_days IS NULL OR max_credit_term_days >= 1");
        builder.HasCheck("max_total_extension_days", "max_total_extension_days >= 1");
        builder.HasCheck("max_extension_days_per_rollover", "max_extension_days_per_rollover IS NULL OR max_extension_days_per_rollover BETWEEN 1 AND 1095");
        builder.HasCheck("credit_suspension_warning_days", "credit_suspension_warning_days IS NULL OR credit_suspension_warning_days BETWEEN 1 AND 365");
    }
}
