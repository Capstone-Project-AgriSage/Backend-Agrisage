using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Debt.Enums;

namespace AgriSage.Domain.Features.Debt;

// The terms a customer accepts for one credit purchase (policy of 2026-12-15). They are a copy of the store policy and the
// credit tier at that moment, so a later change of either never changes an accepted purchase. Rates are percent per month.
public sealed record CreditTerms
{
    public CreditScheduleRules Rules { get; init; } = CreditScheduleRules.Legacy;
    public Guid? TierId { get; init; }

    public const int MinInterestFreeMonths = 0;
    public const int DefaultInterestFreeMonths = 1;
    public const int MaxInterestFreeMonths = 3;

    // The smallest principal of one instalment, in VND.
    public const decimal MinInstallmentPrincipal = 100_000m;

    // 1.64 % a month is 19.95 % over 365 days: the highest two-decimal rate below the 20 % a year of Article 468 of the
    // 2015 Civil Code when a month counts as 30 days.
    public const decimal MaxMonthlyRate = 1.64m;

    public static IReadOnlyList<int> InstallmentCounts { get; } = [2, 3, 6, 9, 12];

    private CreditTerms(CreditPlanType plan, int installments, int interestFreeMonths, decimal monthlyRate, decimal overdueMonthlyRate)
    {
        if (!IsRate(monthlyRate) || !IsRate(overdueMonthlyRate))
            throw new DomainException($"Interest rates must be between 0 and {MaxMonthlyRate} percent a month.");
        if (!IsInterestFreeMonths(interestFreeMonths))
            throw new DomainException($"Interest-free months must be between {MinInterestFreeMonths} and {MaxInterestFreeMonths}.");
        Plan = plan;
        Installments = installments;
        InterestFreeMonths = interestFreeMonths;
        MonthlyRate = monthlyRate;
        OverdueMonthlyRate = overdueMonthlyRate;
    }

    public CreditPlanType Plan { get; }

    // 1 for the plans paid once.
    public int Installments { get; }

    public int InterestFreeMonths { get; }

    // In-term interest; always 0 for EndOfMonth.
    public decimal MonthlyRate { get; }

    public decimal OverdueMonthlyRate { get; }

    public static CreditTerms EndOfMonth(int interestFreeMonths, decimal overdueMonthlyRate) =>
        new(CreditPlanType.EndOfMonth, 1, interestFreeMonths, 0, overdueMonthlyRate);

    public static CreditTerms SeasonEnd(int interestFreeMonths, decimal monthlyRate, decimal overdueMonthlyRate) =>
        new(CreditPlanType.SeasonEnd, 1, interestFreeMonths, monthlyRate, overdueMonthlyRate);

    public static CreditTerms InInstallments(int installments, int interestFreeMonths, decimal monthlyRate, decimal overdueMonthlyRate) =>
        InstallmentCounts.Contains(installments)
            ? new(CreditPlanType.Installments, installments, interestFreeMonths, monthlyRate, overdueMonthlyRate)
            : throw new DomainException($"A purchase is paid in {string.Join(", ", InstallmentCounts)} instalments.");

    // The terms stored on an order or a debt. One instalment is what remains of a plan whose received goods were too small.
    public static CreditTerms Restore(CreditPlanType plan, int installments, int interestFreeMonths, decimal monthlyRate, decimal overdueMonthlyRate) =>
        installments == 1 || plan == CreditPlanType.Installments && InstallmentCounts.Contains(installments)
            ? new(plan, installments, interestFreeMonths, monthlyRate, overdueMonthlyRate)
            : throw new DomainException("The stored credit terms are not valid.");

    // The terms that apply to the goods really received. Fewer goods than ordered may be too small for the chosen number of
    // instalments: the largest number that keeps the minimum is used, or one payment after a month. Goods received after the
    // season is due cannot wait for it: they are paid at the end of the month.
    public CreditTerms ForReceived(decimal principal, DateOnly receivedOn, DateOnly? seasonDue) => Plan switch
    {
        CreditPlanType.Installments when principal < Installments * Rules.MinimumPrincipal => new CreditTerms(Plan,
            Rules.CountsFor(principal).Where(count => count < Installments).DefaultIfEmpty(1).Max(),
            InterestFreeMonths, MonthlyRate, OverdueMonthlyRate) { Rules = Rules, TierId = TierId },
        CreditPlanType.SeasonEnd when seasonDue is not { } due || due < receivedOn => EndOfMonth(InterestFreeMonths, OverdueMonthlyRate) with { Rules = Rules, TierId = TierId },
        _ => this,
    };

    public static bool IsRate(decimal rate) => rate is >= 0 and <= MaxMonthlyRate && decimal.Round(rate, 2) == rate;

    public static bool IsInterestFreeMonths(int months) => months is >= MinInterestFreeMonths and <= MaxInterestFreeMonths;

    // The instalment counts a purchase of this value may choose; empty below two minimum instalments.
    public static IReadOnlyList<int> InstallmentCountsFor(decimal principal) =>
        InstallmentCounts.Where(count => principal >= count * MinInstallmentPrincipal).ToList();
}
