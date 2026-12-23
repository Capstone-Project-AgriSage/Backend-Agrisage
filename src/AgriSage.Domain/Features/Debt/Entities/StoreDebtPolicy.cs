using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;

namespace AgriSage.Domain.Features.Debt.Entities;

// Reminder offsets in days from the due date (CS-09, D10): N2 before it, N4 and N5 after it. N1 is the season's harvest
// start and N3 the due date itself, so they need no setting.
public sealed record DebtReminderOffsets(int N2, int N4, int N5)
{
    public static DebtReminderOffsets Default { get; } = new(-7, 14, 30);
}

// One per store (store_debt_policies): the owner's debt settings, with the defaults of the policy document.
public sealed class StoreDebtPolicy : SoftDeletableEntity, IHasConcurrencyVersion
{
    private StoreDebtPolicy()
    {
    }

    public StoreDebtPolicy(Guid storeId)
    {
        StoreId = Guard.NotEmpty(storeId);
        Update(30, DebtReminderOffsets.Default, staffRolloverLimit: 1, ownerReviewAfterRollovers: 2,
            onTimeSeasonsForLimitRaise: 2, maxCreditTermDays: null, maxTotalExtensionDays: 365);
    }

    public CreditScheduleRules? ScheduleRules { get; private set; }

    public void ConfigureSchedule(int? day, long? minimum, int[]? months, InstallmentLimits? limits = null)
    {
        if (day is null && minimum is null && months is null && limits is null) return;
        var previous = ScheduleRules ?? CreditScheduleRules.Legacy;
        ScheduleRules = CreditScheduleRules.Create(day ?? previous.CutoffDay, minimum ?? previous.MinimumPrincipal, months ?? previous.Counts())
            .WithLimits(limits ?? previous.Limits);
    }

    public Guid StoreId { get; private set; }

    // CS-05: grace days after the harvest, proposed for a new season.
    public int DefaultGraceDays { get; private set; }

    public DebtReminderOffsets ReminderOffsets { get; private set; } = DebtReminderOffsets.Default;

    // CS-08: Sale staff may roll an entry over while it has fewer rollovers than this; then the owner decides.
    public int DefaultFreeMonths { get; private set; } = CreditTerms.DefaultInterestFreeMonths;

    public void SetDefaultFreeMonths(int value)
    {
        if (!CreditTerms.IsInterestFreeMonths(value)) throw new DomainException("Invalid free months.");
        DefaultFreeMonths = value;
    }

    public int StaffRolloverLimit { get; private set; }

    // CS-08: from this many rollovers the entry appears in "Cần quyết định" for the owner.
    public int OwnerReviewAfterRollovers { get; private set; }

    // CS-14: on-time seasons in a row before suggesting a higher credit limit.
    public int OnTimeSeasonsForLimitRaise { get; private set; }

    // D4: optional cap on a debt's term from its delivery day (off by default, for year-round crops).
    public int? MaxCreditTermDays { get; private set; }

    // D5: limit of the total extension, counted from the ORIGINAL due date. Staff stay within it; the owner may go beyond
    // with a reason.
    public int MaxTotalExtensionDays { get; private set; }

    public int? MaxExtensionDaysPerRollover { get; private set; }

    // Warning only: the owner still decides whether to suspend credit (CS-10).
    public int? CreditSuspensionWarningDays { get; private set; }

    // F3.20: the day debt reminders started for this store (T0). Null = not started: the reminder job sends nothing.
    // Set once and never changed, so reminder milestones before it are never sent late. Not part of Update.
    public DateOnly? RemindersStartDate { get; private set; }

    // Percent per month on unpaid principal, offered to new credit purchases only; an accepted purchase keeps its own copy.
    public decimal MonthlyInterestRate { get; private set; } = 1m;

    // Replaces MonthlyInterestRate on the part that is past its due date.
    public decimal OverdueMonthlyRate { get; private set; } = 1.5m;

    // New credit is refused while an undisputed debt is more than this many days past its due date (2026-12-18, default 7).
    // 0 refuses it from the first overdue day. The owner may still allow one order, with a reason.
    public int OverdueCreditBlockDays { get; private set; } = DefaultOverdueCreditBlockDays;

    public const int DefaultOverdueCreditBlockDays = 7;

    public long Version { get; private set; }

    public void UpdateInterestRates(decimal monthlyInterestRate, decimal overdueMonthlyRate)
    {
        if (!CreditTerms.IsRate(monthlyInterestRate) || !CreditTerms.IsRate(overdueMonthlyRate))
            throw new DomainException($"Interest rates must be between 0 and {CreditTerms.MaxMonthlyRate} percent a month.");
        MonthlyInterestRate = monthlyInterestRate;
        OverdueMonthlyRate = overdueMonthlyRate;
    }

    // Returns false (and changes nothing) when reminders already started; the first date stays.
    public void UpdateOverdueCreditBlockDays(int days)
    {
        if (days is < 0 or > DebtLimits.MaxTermDays)
            throw new DomainException($"The overdue days before credit is refused must be between 0 and {DebtLimits.MaxTermDays}.");
        OverdueCreditBlockDays = days;
    }

    // The last due date that still allows new credit today: a debt due before it blocks.
    public DateOnly OverdueBlockingBefore(DateOnly today) => today.AddDays(-OverdueCreditBlockDays);

    public bool StartReminders(DateOnly startDate)
    {
        if (RemindersStartDate is not null) return false;
        RemindersStartDate = startDate;
        return true;
    }

    public void Update(int defaultGraceDays, DebtReminderOffsets reminderOffsets, int staffRolloverLimit,
        int ownerReviewAfterRollovers, int onTimeSeasonsForLimitRaise, int? maxCreditTermDays, int maxTotalExtensionDays,
        int? maxExtensionDaysPerRollover = null, int? creditSuspensionWarningDays = null)
    {
        if (defaultGraceDays is < 0 or > CropSeason.MaxGraceDays)
            throw new DomainException($"Default grace days must be between 0 and {CropSeason.MaxGraceDays}.");
        ArgumentNullException.ThrowIfNull(reminderOffsets);
        if (reminderOffsets.N2 >= 0 || reminderOffsets.N4 <= 0 || reminderOffsets.N5 <= reminderOffsets.N4)
            throw new DomainException("Reminders need N2 before the due date, N4 after it and N5 after N4.");
        if (staffRolloverLimit < 0)
            throw new DomainException("The staff rollover limit cannot be negative.");
        if (ownerReviewAfterRollovers < staffRolloverLimit)
            throw new DomainException("Owner review cannot start before the staff rollover limit is used up.");
        // At 0 every entry would count as "needs a decision" (rolloverCount >= 0), emptying the screen of its meaning.
        if (ownerReviewAfterRollovers < 1)
            throw new DomainException("Owner review must start after at least one rollover.");
        if (onTimeSeasonsForLimitRaise < 1)
            throw new DomainException("At least one on-time season is needed before suggesting a higher limit.");
        if (maxCreditTermDays is < 1)
            throw new DomainException("The maximum credit term must be at least one day.");
        if (maxTotalExtensionDays < 1)
            throw new DomainException("The total extension limit must be at least one day.");

        if (maxExtensionDaysPerRollover is < 1 or > DebtLimits.MaxHorizonDays)
            throw new DomainException("The per-rollover extension limit must be between 1 and 1095 days.");
        if (creditSuspensionWarningDays is < 1 or > DebtLimits.MaxTermDays)
            throw new DomainException("The credit suspension warning must be between 1 and 365 days.");

        MaxExtensionDaysPerRollover = maxExtensionDaysPerRollover;
        CreditSuspensionWarningDays = creditSuspensionWarningDays;
        DefaultGraceDays = defaultGraceDays;
        ReminderOffsets = reminderOffsets;
        StaffRolloverLimit = staffRolloverLimit;
        OwnerReviewAfterRollovers = ownerReviewAfterRollovers;
        OnTimeSeasonsForLimitRaise = onTimeSeasonsForLimitRaise;
        MaxCreditTermDays = maxCreditTermDays;
        MaxTotalExtensionDays = maxTotalExtensionDays;
    }

    public bool StaffMayRollOver(int rolloverCount) => rolloverCount < StaffRolloverLimit;

    public bool ExceedsRolloverExtension(DateOnly currentDueDate, DateOnly newDueDate) =>
        MaxExtensionDaysPerRollover is { } days && newDueDate.DayNumber - currentDueDate.DayNumber > days;

    public bool ExceedsTotalExtension(DateOnly originalDueDate, DateOnly newDueDate) =>
        newDueDate.DayNumber - originalDueDate.DayNumber > MaxTotalExtensionDays;
}
