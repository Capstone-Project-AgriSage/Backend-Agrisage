using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Enums;

namespace AgriSage.UnitTests.Domain.Features.Debt;

// The figures of the approved credit policy (2026-12-15): a 10,000,000 VND purchase at 1 % a month, 1.5 % when overdue.
public sealed class CreditInterestTests
{
    private const decimal Purchase = 10_000_000m;
    private static readonly DateOnly Received = new(2027, 1, 10);

    [Fact]
    public void Zero_free_months_charge_from_the_day_after_receipt_even_in_a_leap_year()
    {
        var received = new DateOnly(2028, 2, 29);
        var terms = Split(2, 0);
        var plan = CreditInterest.Schedule(terms, 1_000_001, received);
        Assert.Equal(1_000_001m, plan.Sum(p => p.Principal));
        Assert.Equal(15_000m, plan.Sum(p => p.Interest));
        Assert.Equal(new DateOnly(2028, 3, 1), CreditInterest.MonthBegins(received, 1));
        Assert.Equal(0m, CreditInterest.Schedule(CreditTerms.EndOfMonth(0, 1.5m), 1_000_001, received).Single().Interest);
    }

    private static CreditTerms Split(int count, int free = 1) => CreditTerms.InInstallments(count, free, 1m, 1.5m);

    [Theory]
    [InlineData(2, 50_000, 0, 0)]
    [InlineData(3, 100_000, 33_333, 0)]
    [InlineData(6, 250_000, 166_668, 99_999)]
    [InlineData(9, 400_000, 311_108, 233_334)]
    [InlineData(12, 550_000, 458_330, 375_003)]
    public void Instalment_interest_matches_the_policy_table_to_a_few_dong_because_every_month_is_equal(int count, int regular, int loyal, int vip)
    {
        Assert.Equal([regular, loyal, vip], new[] { 1, 2, 3 }
            .Select(free => (int)CreditInterest.Schedule(Split(count, free), Purchase, Received).Sum(i => i.Interest)));
    }

    [Theory]
    [InlineData(1, 300_000)]
    [InlineData(2, 200_000)]
    [InlineData(3, 100_000)]
    public void Season_end_interest_matches_the_policy_table(int free, int expected)
    {
        var plan = Assert.Single(CreditInterest.Schedule(CreditTerms.SeasonEnd(free, 1m, 1.5m), Purchase, Received, Received.AddMonths(4)));
        Assert.Equal((Purchase, expected, Received.AddMonths(4)), (plan.Principal, plan.Interest, plan.DueDate));
    }

    [Fact]
    public void Six_instalments_match_the_policy_schedule_line_by_line()
    {
        var schedule = CreditInterest.Schedule(Split(6), Purchase, Received);
        Assert.Equal(
        [
            (1, 10_000_000m, 1_666_666m, 0m, 1_666_666m),
            (2, 8_333_334m, 1_666_666m, 50_000m, 1_716_666m),
            (3, 6_666_668m, 1_666_666m, 50_000m, 1_716_666m),
            (4, 5_000_002m, 1_666_666m, 50_000m, 1_716_666m),
            (5, 3_333_336m, 1_666_666m, 50_000m, 1_716_666m),
            (6, 1_666_670m, 1_666_670m, 50_000m, 1_716_670m)
        ], schedule.Select(i => (i.Number, i.OpeningPrincipal, i.Principal, i.Interest, i.Total)));
        Assert.Equal(Enumerable.Range(1, 6).Select(n => new DateOnly(2027, 1 + n, 10)), schedule.Select(i => i.DueDate));
    }

    [Theory]
    [InlineData("2027-01-01", "2027-01-31")]
    [InlineData("2027-01-20", "2027-01-31")]
    [InlineData("2027-01-21", "2027-02-28")]
    [InlineData("2027-01-31", "2027-02-28")]
    [InlineData("2027-12-25", "2028-01-31")]
    [InlineData("2028-01-30", "2028-02-29")]
    public void End_of_month_is_due_this_month_or_the_next_from_day_21_and_costs_nothing(string received, string due)
    {
        var plan = Assert.Single(CreditInterest.Schedule(CreditTerms.EndOfMonth(1, 1.5m), Purchase, DateOnly.Parse(received)));
        Assert.Equal((DateOnly.Parse(due), Purchase, 0m), (plan.DueDate, plan.Principal, plan.Interest));
    }

    [Fact]
    public void Monthly_due_dates_keep_the_day_received_after_a_short_month()
    {
        var dates = CreditInterest.Schedule(Split(3), Purchase, new(2027, 1, 31)).Select(i => i.DueDate);
        Assert.Equal([new(2027, 2, 28), new(2027, 3, 31), new(2027, 4, 30)], dates);
    }

    [Fact]
    public void Paying_everything_early_leaves_only_the_interest_of_the_months_begun()
    {
        Assert.Equal((0, 0), Simulate(Split(6), payOffOn: Received.AddMonths(1)));
        Assert.Equal((100_000, 0), Simulate(Split(6), payOffOn: Received.AddMonths(3)));
        // The whole month counts as soon as it begins.
        Assert.Equal((150_000, 0), Simulate(Split(6), payOffOn: Received.AddMonths(3).AddDays(1)));
        Assert.Equal((250_000, 0), Simulate(Split(6), payOffOn: Received.AddMonths(6)));
    }

    [Fact]
    public void Thirty_days_late_on_the_first_instalment_adds_25000_and_no_monthly_interest_on_it()
    {
        Assert.Equal((250_000, 25_000), Simulate(Split(6), payOffOn: Received.AddMonths(6), firstPaidOn: Received.AddMonths(1).AddDays(30)));
    }

    [Fact]
    public void End_of_month_gains_overdue_interest_only_after_its_due_date()
    {
        var terms = CreditTerms.EndOfMonth(1, 1.5m);
        Assert.Equal((0, 0), Simulate(terms, new(2027, 1, 31)));
        Assert.Equal((0, 5_000), Simulate(terms, new(2027, 2, 1)));
        Assert.Equal((0, 150_000), Simulate(terms, new(2027, 3, 2)));
    }

    [Fact]
    public void Season_end_moves_from_monthly_to_overdue_interest_after_its_due_date()
    {
        // Due inside the fourth month: months 2 to 4 count in full, then only overdue interest.
        var due = Received.AddMonths(3).AddDays(10);
        Assert.Equal((300_000, 0), Simulate(CreditTerms.SeasonEnd(1, 1m, 1.5m), due, seasonDue: due));
        Assert.Equal((300_000, 300_000), Simulate(CreditTerms.SeasonEnd(1, 1m, 1.5m), due.AddDays(60), seasonDue: due));
    }

    [Fact]
    public void A_daily_run_equals_a_single_run_and_repeating_a_day_adds_nothing()
    {
        var terms = Split(3);
        var balances = Balances(terms);
        var end = Received.AddMonths(3).AddDays(47);
        var once = CreditInterest.Accrue(terms, Received, balances, Received, end);
        decimal monthly = 0, overdue = 0;
        for (var day = Received.AddDays(1); day <= end; day = day.AddDays(1))
        {
            var step = CreditInterest.Accrue(terms, Received, balances, day.AddDays(-1), day);
            monthly += step.Months.Sum(m => m.Amount);
            overdue += step.Overdue.Sum(o => o.Amount);
            balances = Carry(balances, step);
        }

        Assert.Equal(once.Months.Sum(m => m.Amount), monthly);
        Assert.Equal(CostRounding.RoundMoney(once.Overdue.Sum(o => o.Amount)), CostRounding.RoundMoney(overdue));
        var again = CreditInterest.Accrue(terms, Received, balances, end, end);
        Assert.Empty(again.Months);
        Assert.Empty(again.Overdue);
        Assert.Empty(CreditInterest.Accrue(terms, Received, balances.Select(b => b with { Principal = 0 }).ToList(), Received, end).Months);
    }

    [Fact]
    public void Instalments_need_100000_of_principal_each()
    {
        Assert.Empty(CreditTerms.InstallmentCountsFor(199_999m));
        Assert.Equal([2], CreditTerms.InstallmentCountsFor(200_000m));
        Assert.Equal([2, 3, 6, 9], CreditTerms.InstallmentCountsFor(1_199_999m));
        Assert.Equal([2, 3, 6, 9, 12], CreditTerms.InstallmentCountsFor(1_200_000m));
    }

    [Fact]
    public void Invalid_terms_are_rejected()
    {
        foreach (var count in new[] { 0, 1, 4, 5, 13 }) Assert.Throws<DomainException>(() => Split(count));
        foreach (var free in new[] { -1, 4 }) Assert.Throws<DomainException>(() => Split(2, free));
        foreach (var rate in new[] { -0.01m, 1.65m, 1.005m })
        {
            Assert.Throws<DomainException>(() => CreditTerms.InInstallments(2, 1, rate, 1.5m));
            Assert.Throws<DomainException>(() => CreditTerms.EndOfMonth(1, rate));
        }

        Assert.True(CreditTerms.MaxMonthlyRate * 365 / CreditInterest.DaysPerMonth < 20m);
        var season = CreditTerms.SeasonEnd(1, 1m, 1.5m);
        Assert.Throws<DomainException>(() => CreditInterest.Schedule(season, Purchase, Received));
        Assert.Throws<DomainException>(() => CreditInterest.Schedule(season, Purchase, Received, Received.AddDays(-1)));
        Assert.Throws<DomainException>(() => CreditInterest.Schedule(Split(2), 0, Received));
    }

    [Theory]
    [InlineData(10_000_000)]
    [InlineData(1_200_001)]
    [InlineData(7_654_321)]
    public void Every_interest_month_of_a_schedule_costs_the_same_and_the_free_months_cost_nothing(int principal)
    {
        foreach (var count in CreditTerms.InstallmentCounts)
            foreach (var free in new[] { 1, 2, 3 })
            {
                var schedule = CreditInterest.Schedule(Split(count, free), principal, Received);
                Assert.All(schedule.Where(i => i.Number <= free), i => Assert.Equal(0m, i.Interest));
                Assert.True(schedule.Where(i => i.Number > free).Select(i => i.Interest).Distinct().Count() <= 1);
                // Spreading changes when the interest is paid, not how much: 1 % of what is still owed each month.
                var declining = schedule.Where(i => i.Number > free).Sum(i => i.OpeningPrincipal * 0.01m);
                Assert.InRange(schedule.Sum(i => i.Interest) - declining, -count, count);
            }
    }

    // Whatever is paid ahead, returned or postponed: no month and no total above 1 % of the principal really owed so far.
    [Fact]
    public void Spreading_never_charges_more_than_the_principal_owed_has_earned()
    {
        var random = new Random(16122026);
        for (var run = 0; run < 500; run++)
        {
            var (count, free) = (CreditTerms.InstallmentCounts[random.Next(5)], random.Next(1, 4));
            var terms = Split(count, free);
            var balances = Balances(terms);
            decimal charged = 0, earned = 0;
            var postponed = 0;
            for (var month = 1; month <= count + 4; month++)
            {
                var (from, to) = (Received.AddMonths(month - 1), Received.AddMonths(month));
                var begins = CreditInterest.MonthBegins(Received, month);
                if (month > free) earned += balances.Where(b => b.DueDate >= begins).Sum(b => b.Principal) * 0.01m;
                var step = CreditInterest.Accrue(terms, Received, balances, from, to);
                charged += step.Months.Sum(m => m.Amount);
                Assert.True(charged <= earned + month, $"run {run}, month {month}: {charged} > {earned}");
                balances = Carry(balances, step).Select(b =>
                    b.DueDate <= to || random.Next(6) == 0 ? b with { Principal = 0 }
                    : random.Next(6) == 0 ? b with { Principal = decimal.Floor(b.Principal / 2) }
                    : postponed < 2 && random.Next(12) == 0 && ++postponed > 0 ? b with { DueDate = b.DueDate.AddMonths(2) } : b).ToList();
            }
        }
    }

    [Fact]
    public void Postponing_the_last_payment_costs_the_rate_for_its_extra_months()
    {
        var terms = Split(6);
        var balances = Balances(terms).Select(b => b.Number == 6 ? b with { DueDate = Received.AddMonths(8) } : b).ToList();
        decimal total = 0;
        for (var month = 1; month <= 8; month++)
        {
            var step = CreditInterest.Accrue(terms, Received, balances, Received.AddMonths(month - 1), Received.AddMonths(month));
            total += step.Months.Sum(m => m.Amount);
            balances = Carry(balances, step).Select(b => b.DueDate <= Received.AddMonths(month) ? b with { Principal = 0 } : b).ToList();
        }

        // 250,000 and two months of 1 % on 1,666,670.
        Assert.InRange(total, 283_331m, 283_335m);
    }

    [Theory]
    [InlineData(10_000_000)]
    [InlineData(1_200_001)]
    [InlineData(499_999_999)]
    public void Every_schedule_adds_up_to_the_principal(int principal)
    {
        foreach (var count in CreditTerms.InstallmentCounts)
        {
            var schedule = CreditInterest.Schedule(Split(count), principal, Received);
            Assert.Equal((count, (decimal)principal), (schedule.Count, schedule.Sum(i => i.Principal)));
            Assert.All(schedule, i => Assert.True(i.Principal > 0 && CostRounding.IsMoney(i.Principal) && CostRounding.IsMoney(i.Interest)));
        }
    }

    private static List<InstallmentBalance> Balances(CreditTerms terms, DateOnly? seasonDue = null) =>
        CreditInterest.Schedule(terms, Purchase, Received, seasonDue).Select(i => new InstallmentBalance(i.Number, i.DueDate, i.Principal)).ToList();

    private static List<InstallmentBalance> Carry(List<InstallmentBalance> balances, AccruedInterest step) =>
        balances.Select(b => b with { Deferred = step.Deferred[b.Number] }).ToList();

    // Runs day by day: each payment on its due date, the first one on firstPaidOn, and everything left on payOffOn.
    private static (int Monthly, int Overdue) Simulate(CreditTerms terms, DateOnly payOffOn, DateOnly? firstPaidOn = null, DateOnly? seasonDue = null)
    {
        var balances = Balances(terms, seasonDue);
        decimal monthly = 0, overdue = 0;
        for (var day = Received.AddDays(1); day <= payOffOn; day = day.AddDays(1))
        {
            var step = CreditInterest.Accrue(terms, Received, balances, day.AddDays(-1), day);
            monthly += step.Months.Sum(m => m.Amount);
            overdue += step.Overdue.Sum(o => o.Amount);
            balances = Carry(balances, step);
            if (terms.Plan == CreditPlanType.Installments)
                balances = balances.Select(b => (b.Number == 1 ? firstPaidOn ?? b.DueDate : b.DueDate) <= day ? b with { Principal = 0 } : b).ToList();
        }

        return ((int)monthly, (int)CostRounding.RoundMoney(overdue));
    }
}
