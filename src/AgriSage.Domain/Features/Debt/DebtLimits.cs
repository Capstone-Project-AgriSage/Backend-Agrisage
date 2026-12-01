namespace AgriSage.Domain.Features.Debt;

// Practical ceilings of the debt inputs, so a mistyped number or year is refused instead of saved (a debt due in 9999 is
// never overdue, a term of billions of days breaks the due-date arithmetic). Requests are checked; values stored before
// keep working until someone changes them.
public static class DebtLimits
{
    // The longest term of a credit tier or of the store cap, and the farthest a reminder milestone lies from the due date.
    public const int MaxTermDays = 365;

    // How far from today a due date, a harvest or the total extension of a debt may reach (three years).
    public const int MaxHorizonDays = 1095;

    // Rollover counts and on-time seasons of the store policy.
    public const int MaxCount = 10;

    // A harvest (start to end) lasts at most a year.
    public const int MaxHarvestDays = 365;

    public static bool WithinDueDateRange(DateOnly dueDate, DateOnly today) =>
        dueDate >= today.AddDays(-MaxHorizonDays) && dueDate <= today.AddDays(MaxHorizonDays);
}
