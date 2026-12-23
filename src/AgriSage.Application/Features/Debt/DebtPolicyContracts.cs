using System.Globalization;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;
using FluentValidation;

namespace AgriSage.Application.Features.Debt;

// F3.12: the store debt policy (CS-05, CS-08, CS-09, CS-14, D4, D5). Reminder offsets are days from the due date: N2 before
// it (negative), N4 and N5 after it.
public sealed record DebtReminderOffsetsDto(int N2, int N4, int N5);

// IsDefault: the store has not saved a policy yet; the values are the documented defaults and Version is 0.
public sealed record DebtPolicyResponse(
    int DefaultGraceDays,
    DebtReminderOffsetsDto ReminderOffsets,
    int StaffRolloverLimit,
    int OwnerReviewAfterRollovers,
    int OnTimeSeasonsForLimitRaise,
    int? MaxCreditTermDays,
    int MaxTotalExtensionDays,
    long Version,
    bool IsDefault,
    DateOnly? RemindersStartDate = null,
    int? MaxExtensionDaysPerRollover = null,
    int? CreditSuspensionWarningDays = null,
    decimal MonthlyInterestRate = 0,
    decimal OverdueMonthlyRate = 0,
    int OverdueCreditBlockDays = StoreDebtPolicy.DefaultOverdueCreditBlockDays, int CutoffDay = 20, long MinimumPrincipal = 100000,
    [property: System.Text.Json.Serialization.JsonIgnore] string? AllowedMonthsCsv = null,
    InstallmentLimits? InstallmentLimits = null, int DefaultFreeMonths = 1)
{
    public int[] AllowedMonths => (AllowedMonthsCsv ?? CreditScheduleRules.Legacy.AllowedMonths).Split(',').Select(int.Parse).ToArray();
}

// Replaces the whole policy (owner only). Version is the one last read (0 while the store has no policy).
// Interest rates are percent per month; a client that omits one keeps the saved rate. OverdueCreditBlockDays: new credit is
// refused once a debt is more than this many days overdue; omitted keeps the saved value.
public sealed record UpdateDebtPolicyRequest(
    int DefaultGraceDays,
    DebtReminderOffsetsDto ReminderOffsets,
    int StaffRolloverLimit,
    int OwnerReviewAfterRollovers,
    int OnTimeSeasonsForLimitRaise,
    int? MaxCreditTermDays,
    int MaxTotalExtensionDays,
    long Version,
    string? Reason = null,
    int? MaxExtensionDaysPerRollover = null,
    int? CreditSuspensionWarningDays = null,
    decimal? MonthlyInterestRate = null,
    decimal? OverdueMonthlyRate = null,
    int? OverdueCreditBlockDays = null, int? CutoffDay = null, long? MinimumPrincipal = null, int[]? AllowedMonths = null,
    InstallmentLimits? InstallmentLimits = null, int? DefaultFreeMonths = null);

public interface IDebtPolicyService
{
    Task<DebtPolicyResponse> GetAsync(CancellationToken token);
    Task<DebtPolicyResponse> UpdateAsync(UpdateDebtPolicyRequest request, CancellationToken token);
}

// The same rules as StoreDebtPolicy.Update, checked early for a 400 with the field name.
public sealed class UpdateDebtPolicyRequestValidator : AbstractValidator<UpdateDebtPolicyRequest>
{
    private static readonly string RateMessage = string.Create(CultureInfo.InvariantCulture,
        $"The interest rate must be between 0 and {CreditTerms.MaxMonthlyRate} percent a month, with at most two decimals.");

    public UpdateDebtPolicyRequestValidator()
    {
        RuleFor(r => r.DefaultGraceDays).InclusiveBetween(0, CropSeason.MaxGraceDays);
        RuleFor(r => r.ReminderOffsets).NotNull();
        When(r => r.ReminderOffsets is not null, () =>
        {
            RuleFor(r => r.ReminderOffsets.N2).InclusiveBetween(-DebtLimits.MaxTermDays, -1).OverridePropertyName("reminderOffsets.n2");
            RuleFor(r => r.ReminderOffsets.N4).InclusiveBetween(1, DebtLimits.MaxTermDays).OverridePropertyName("reminderOffsets.n4");
            RuleFor(r => r.ReminderOffsets.N5).GreaterThan(r => r.ReminderOffsets.N4).LessThanOrEqualTo(DebtLimits.MaxTermDays)
                .OverridePropertyName("reminderOffsets.n5");
        });
        RuleFor(r => r.StaffRolloverLimit).InclusiveBetween(0, DebtLimits.MaxCount);
        RuleFor(r => r.OwnerReviewAfterRollovers).GreaterThanOrEqualTo(r => r.StaffRolloverLimit).InclusiveBetween(1, DebtLimits.MaxCount);
        RuleFor(r => r.OnTimeSeasonsForLimitRaise).InclusiveBetween(1, DebtLimits.MaxCount);
        RuleFor(r => r.MaxCreditTermDays).InclusiveBetween(1, DebtLimits.MaxTermDays).When(r => r.MaxCreditTermDays.HasValue);
        RuleFor(r => r.MaxTotalExtensionDays).InclusiveBetween(1, DebtLimits.MaxHorizonDays);
        RuleFor(r => r.Version).GreaterThanOrEqualTo(0);
        RuleFor(r => r.Reason).MaximumLength(1000);
        RuleFor(r => r.MaxExtensionDaysPerRollover).InclusiveBetween(1, DebtLimits.MaxHorizonDays).When(r => r.MaxExtensionDaysPerRollover.HasValue);
        RuleFor(r => r.CreditSuspensionWarningDays).InclusiveBetween(1, DebtLimits.MaxTermDays).When(r => r.CreditSuspensionWarningDays.HasValue);
        RuleFor(r => r.MonthlyInterestRate).Must(rate => rate is null || CreditTerms.IsRate(rate.Value)).WithMessage(RateMessage);
        RuleFor(r => r.OverdueMonthlyRate).Must(rate => rate is null || CreditTerms.IsRate(rate.Value)).WithMessage(RateMessage);
        RuleFor(r => r.InstallmentLimits).Must((r, limits) => limits is null || limits.ValidFor(r.AllowedMonths ?? []))
            .WithMessage("Giới hạn phải không âm và tổng số tháng phải đủ cho tất cả kỳ hạn đã chọn.");
        RuleFor(r => r.Reason).NotEmpty().When(r => r.DefaultFreeMonths.HasValue);
        RuleFor(r => r.DefaultFreeMonths).InclusiveBetween(0, 3);
        RuleFor(r => r.CutoffDay).InclusiveBetween(1, 31);
        RuleFor(r => r.MinimumPrincipal).InclusiveBetween(1L, 999_999_999_999L);
        RuleFor(r => r.AllowedMonths).Must(m => m is null || (m.Length > 0 && m.Distinct().Count() == m.Length
            && m.All(CreditTerms.InstallmentCounts.Contains)));
        RuleFor(r => r.OverdueCreditBlockDays).InclusiveBetween(0, DebtLimits.MaxTermDays).When(r => r.OverdueCreditBlockDays.HasValue);
    }
}
