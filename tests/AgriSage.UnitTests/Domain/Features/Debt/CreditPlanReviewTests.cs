using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Credit.Entities;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;

namespace AgriSage.UnitTests.Domain.Features.Debt;

// The changes agreed after the review of the credit plans (2026-12-18).
public sealed class CreditPlanReviewTests
{
    private const decimal Purchase = 10_000_000m;
    private static readonly DateOnly Received = new(2027, 1, 10);

    [Theory]
    [InlineData(false, 250_000, 250_000)]
    [InlineData(true, 283_331, 283_335)]
    public void Moving_the_last_payment_two_months_later_costs_nothing_more_without_interest(bool chargeInterest, int low, int high)
    {
        var terms = CreditTerms.InInstallments(6, 1, 1m, 1.5m);
        var balances = CreditInterest.Schedule(terms, Purchase, Received)
            .Select(i => new InstallmentBalance(i.Number, i.Number == 6 ? Received.AddMonths(8) : i.DueDate, i.Principal,
                EarnsUntil: i.Number == 6 && !chargeInterest ? i.DueDate : null)).ToList();
        decimal monthly = 0, overdue = 0;
        for (var month = 1; month <= 8; month++)
        {
            var step = CreditInterest.Accrue(terms, Received, balances, Received.AddMonths(month - 1), Received.AddMonths(month));
            monthly += step.Months.Sum(m => m.Amount);
            overdue += step.Overdue.Sum(o => o.Amount);
            balances = balances.Select(b => b with { Deferred = step.Deferred[b.Number] })
                .Select(b => b.DueDate <= Received.AddMonths(month) ? b with { Principal = 0 } : b).ToList();
        }

        Assert.InRange(monthly, low, high);
        Assert.Equal(0m, overdue);
    }

    [Fact]
    public void The_interest_end_also_limits_what_the_schedule_still_shows()
    {
        var terms = CreditTerms.InInstallments(3, 1, 1m, 1.5m);
        var schedule = CreditInterest.Schedule(terms, Purchase, Received);
        var moved = schedule.Select(i => new InstallmentBalance(i.Number, i.DueDate.AddMonths(2), i.Principal)).ToList();
        var stopped = CreditInterest.Upcoming(terms, Received, moved.Select((b, n) => b with { EarnsUntil = schedule[n].DueDate }).ToList(), Received).Values.Sum();
        var charged = CreditInterest.Upcoming(terms, Received, moved, Received).Values.Sum();
        // Every payment moved without interest: the purchase still costs what the original schedule showed.
        Assert.Equal(schedule.Sum(i => i.Interest), stopped);
        Assert.True(stopped < charged, $"{stopped} < {charged}");
    }

    [Theory]
    [InlineData(7, "2027-03-01", "2027-02-22")]
    [InlineData(0, "2027-03-01", "2027-03-01")]
    public void Credit_is_refused_only_for_debt_due_more_than_the_set_days_ago(int days, string today, string blockingBefore)
    {
        var policy = new StoreDebtPolicy(Guid.NewGuid());
        Assert.Equal(StoreDebtPolicy.DefaultOverdueCreditBlockDays, policy.OverdueCreditBlockDays);
        policy.UpdateOverdueCreditBlockDays(days);
        Assert.Equal(DateOnly.Parse(blockingBefore), policy.OverdueBlockingBefore(DateOnly.Parse(today)));
        Assert.Throws<DomainException>(() => policy.UpdateOverdueCreditBlockDays(-1));
        Assert.Throws<DomainException>(() => policy.UpdateOverdueCreditBlockDays(366));
    }

    [Fact]
    public void A_tier_may_charge_no_interest_or_use_the_store_rates()
    {
        var tier = new CreditTier(Guid.NewGuid(), "THAN", "Khách thân", 10_000_000m, 30);
        Assert.Equal((null, null), (tier.MonthlyInterestRate, tier.OverdueMonthlyRate));
        tier.SetInterestRates(0m, 0m);
        Assert.Equal((0m, 0m), (tier.MonthlyInterestRate!.Value, tier.OverdueMonthlyRate!.Value));
        tier.SetInterestRates(null, 1.2m);
        Assert.Equal((null, 1.2m), (tier.MonthlyInterestRate, tier.OverdueMonthlyRate));
        Assert.Throws<DomainException>(() => tier.SetInterestRates(1.65m, null));
        Assert.Throws<DomainException>(() => tier.SetInterestRates(null, -0.01m));
    }
}
