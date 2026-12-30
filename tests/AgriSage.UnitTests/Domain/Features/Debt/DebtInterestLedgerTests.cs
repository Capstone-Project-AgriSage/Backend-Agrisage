using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Payments.Enums;

namespace AgriSage.UnitTests.Domain.Features.Debt;

// The signed-off policy of 2026-12-15 on the ledger: one debt per payment of a plan, interest posted by day.
public class DebtInterestLedgerTests
{
    private static readonly DateOnly Received = new(2026, 12, 15);
    private static readonly DateTimeOffset At = new(2026, 12, 15, 3, 0, 0, TimeSpan.Zero);
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly CreditTerms Six = CreditTerms.InInstallments(6, 1, 1m, 1.5m);

    private readonly DebtAccount _account = new(Guid.NewGuid(), Guid.NewGuid());
    private readonly List<DebtEntry> _entries = [];
    private readonly List<DebtTransaction> _ledger = [];

    private void Buy(CreditTerms terms, decimal amount = 10_000_000m, DateOnly? seasonDue = null)
    {
        var (order, movement) = (Guid.NewGuid(), Guid.NewGuid());
        foreach (var p in CreditInterest.Schedule(terms, amount, Received, seasonDue))
        {
            var posting = _account.CreateCreditSaleEntry($"CN-{_entries.Count + 1}", DebtEntrySourceType.Pickup, order, movement,
                p.Principal, 0, p.DueDate, Staff, At, plan: new(terms, p.Number, Received));
            _entries.Add(posting.Entry);
            _ledger.Add(posting.Transaction);
        }
    }

    private void Accrue(DateOnly day)
    {
        _ledger.AddRange(_account.AccrueInterest(_entries, day, At));
        Balanced();
    }

    private void AccrueDaily(DateOnly from, DateOnly to)
    {
        for (var day = from; day <= to; day = day.AddDays(1)) Accrue(day);
    }

    [Theory]
    [InlineData(100749, 201)]
    [InlineData(100750, 202)]
    [InlineData(100751, 202)]
    public void A_half_dong_is_rounded_on_the_total_independently_of_job_frequency(int amount, int expected)
    {
        foreach (var daily in new[] { false, true })
        {
            var ledger = new DebtInterestLedgerTests();
            ledger.Buy(CreditTerms.EndOfMonth(1, 1m), amount);
            var entry = Assert.Single(ledger._entries);
            if (daily) ledger.AccrueDaily(entry.DueDate.AddDays(1), entry.DueDate.AddDays(6));
            ledger.Accrue(entry.DueDate.AddDays(6));
            Assert.Equal(expected, entry.OverdueInterestAmount);
        }
    }

    [Fact]
    public void Fractional_overdue_interest_survives_a_partial_payment()
    {
        Buy(CreditTerms.EndOfMonth(1, 1m), 100750);
        var entry = Assert.Single(_entries);
        AccrueDaily(entry.DueDate.AddDays(1), entry.DueDate.AddDays(3));
        Pay(entry, 50101);
        Assert.Equal(50750m, entry.PrincipalOutstanding);
        Accrue(entry.DueDate.AddDays(6));
        Assert.Equal(152m, entry.OverdueInterestAmount);
        Assert.Equal(51m, entry.OverdueInterestOutstanding);
    }

    private void Pay(DebtEntry entry, decimal amount)
    {
        var payment = new Payment(Guid.NewGuid(), "PAY-1", PaymentContext.DebtRepayment, PaymentMethod.Cash, amount, At);
        payment.MarkPaid(PaymentConfirmationSource.Staff, At, Staff);
        _ledger.Add(_account.ApplyPayment(entry, payment.AllocateToDebtEntry(entry.Id, amount, At, Staff), At, Staff));
        Balanced();
    }

    // What a season of steps must never break: principal + interest = owed, per debt, per account and in the ledger.
    private void Balanced()
    {
        foreach (var e in _entries)
        {
            var lines = _ledger.Where(t => t.DebtEntryId == e.Id).ToList();
            Assert.Equal(e.OutstandingAmount, e.PrincipalOutstanding + e.InterestOutstanding + e.OverdueInterestOutstanding);
            Assert.Equal((e.PrincipalOutstanding, e.InterestOutstanding, e.OverdueInterestOutstanding),
                (lines.Sum(t => t.PrincipalDelta), lines.Sum(t => t.InterestDelta), lines.Sum(t => t.OverdueInterestDelta)));
        }

        Assert.Equal(_account.CurrentBalance, _entries.Sum(e => e.OutstandingAmount));
    }

    private decimal Interest => _entries.Sum(e => e.InterestAmount);

    // Customers read these notes in the debt ledger; a broken file encoding once turned them into garbage.
    [Fact]
    public void Interest_notes_are_readable_vietnamese()
    {
        Buy(Six);
        AccrueDaily(Received, Received.AddMonths(4));

        var monthly = _ledger.Where(t => t.TransactionType == DebtTransactionType.Interest).ToList();
        var overdue = _ledger.Where(t => t.TransactionType == DebtTransactionType.OverdueInterest).ToList();
        Assert.NotEmpty(monthly);
        Assert.NotEmpty(overdue);
        Assert.All(monthly, t => Assert.Matches(@"^Lãi tháng \d+$", t.Note));
        Assert.All(overdue, t => Assert.Matches(@"^Lãi quá hạn \d+ ngày$", t.Note));
    }

    [Fact]
    public void Paying_six_instalments_on_time_costs_the_schedule_and_closes_every_debt()
    {
        Buy(Six);
        var schedule = CreditInterest.Schedule(Six, 10_000_000m, Received);
        var from = Received;
        foreach (var p in schedule)
        {
            AccrueDaily(from.AddDays(1), p.DueDate);
            from = p.DueDate;
            var entry = _entries[p.Number - 1];
            Assert.Equal((p.Principal, p.Interest, 0m), (entry.PrincipalOutstanding, entry.InterestOutstanding, entry.OverdueInterestOutstanding));
            Pay(entry, p.Total);
            Assert.Equal(DebtEntryStatus.Paid, entry.Status);
        }

        Assert.Equal((250_000m, 0m), (Interest, _account.CurrentBalance));
        Accrue(from.AddDays(90));
        Assert.Equal(0m, _account.CurrentBalance);
    }

    [Theory]
    [InlineData(0, 0)]        // within the free month
    [InlineData(3, 100_000)]  // at the due date of payment 3
    public void Paying_everything_early_costs_only_the_months_that_began(int paidOnTime, int interest)
    {
        Buy(Six);
        for (var n = 1; n <= paidOnTime; n++)
        {
            Accrue(Received.AddMonths(n));
            if (n < paidOnTime) Pay(_entries[n - 1], _entries[n - 1].OutstandingAmount);
        }

        if (paidOnTime == 0) Accrue(Received.AddDays(20));
        foreach (var e in _entries.Where(e => e.OutstandingAmount > 0).ToList()) Pay(e, e.OutstandingAmount);
        Accrue(Received.AddMonths(12));
        Assert.Equal((interest, 0m), (Interest, _account.CurrentBalance));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Thirty_days_late_adds_exactly_25000_however_often_the_job_runs(bool daily)
    {
        Buy(Six);
        var due = _entries[0].DueDate;
        if (daily) AccrueDaily(Received.AddDays(1), due.AddDays(30)); else Accrue(due.AddDays(30));
        Assert.Equal((25_000m, 25_000m), (_entries[0].OverdueInterestAmount, _entries.Sum(e => e.OverdueInterestAmount)));
        // The late principal leaves the monthly interest: month 2 counts the five payments not yet due.
        Assert.Equal((0m, 50_000m), (_entries[0].InterestAmount, _entries[1].InterestAmount));
        Assert.Equal(DebtEntryStatus.Open, _entries[0].Status);
    }

    [Fact]
    public void Paying_later_instalments_ahead_lowers_the_months_that_follow()
    {
        Buy(Six);
        Accrue(Received.AddMonths(1));
        Pay(_entries[0], 1_666_666m);
        Pay(_entries[5], 1_666_670m);
        // Without payment 6 (5 of the 15 parts of the interest) a month costs 33,333 and the purchase ends with payment 5.
        for (var n = 2; n <= 5; n++)
        {
            Accrue(Received.AddMonths(n));
            Assert.Equal(33_333m, _entries[n - 1].InterestAmount);
            Pay(_entries[n - 1], _entries[n - 1].OutstandingAmount);
        }

        Accrue(Received.AddMonths(12));
        Assert.Equal((133_332m, 0m), (Interest, _account.CurrentBalance));
    }

    [Fact]
    public void The_same_day_twice_adds_nothing()
    {
        Buy(Six);
        Accrue(Received.AddMonths(2));
        var (balance, lines) = (_account.CurrentBalance, _ledger.Count);
        Accrue(Received.AddMonths(2));
        Accrue(Received.AddMonths(1));
        Assert.Equal((balance, lines), (_account.CurrentBalance, _ledger.Count));
    }

    [Fact]
    public void A_payment_takes_interest_first_then_principal()
    {
        Buy(Six);
        Pay(_entries[0], 1_666_666m);
        Accrue(Received.AddMonths(2).AddDays(10));
        var entry = _entries[1];
        var (interest, overdue) = (entry.InterestOutstanding, entry.OverdueInterestOutstanding);
        Assert.Equal((50_000m, 8_333m), (interest, overdue));
        Pay(entry, interest + overdue + 100_000m);
        Assert.Equal((1_566_666m, 0m, 0m), (entry.PrincipalOutstanding, entry.InterestOutstanding, entry.OverdueInterestOutstanding));
        Assert.Equal(DebtEntryStatus.PartiallyPaid, entry.Status);
    }

    [Fact]
    public void Returned_goods_take_off_principal_and_keep_the_interest()
    {
        Buy(CreditTerms.SeasonEnd(1, 1m, 1.5m), seasonDue: Received.AddMonths(4));
        Accrue(Received.AddMonths(2));
        var entry = Assert.Single(_entries);
        Assert.Equal(100_000m, entry.InterestOutstanding);
        Assert.Throws<DomainException>(() => _account.ApplyReturn(entry, 10_000_001m, Guid.NewGuid(), At, Staff));
        _ledger.Add(_account.ApplyReturn(entry, 4_000_000m, Guid.NewGuid(), At, Staff));
        Accrue(Received.AddMonths(4));
        Assert.Equal((6_000_000m, 220_000m), (entry.PrincipalOutstanding, entry.InterestOutstanding));
        _ledger.Add(_account.ApplyReturn(entry, 6_000_000m, Guid.NewGuid(), At, Staff));
        Balanced();
        Assert.Equal((DebtEntryStatus.PartiallyPaid, 220_000m), (entry.Status, entry.OutstandingAmount));
    }

    [Fact]
    public void Disputed_days_cost_nothing_even_after_the_dispute_ends()
    {
        Buy(CreditTerms.EndOfMonth(1, 1.5m));
        var entry = Assert.Single(_entries);
        Accrue(entry.DueDate);
        entry.Dispute("Sai số lượng", Staff);
        AccrueDaily(entry.DueDate.AddDays(1), entry.DueDate.AddDays(30));
        Assert.Equal(10_000_000m, entry.OutstandingAmount);
        entry.Keep("Đã kiểm tra", Staff);
        Accrue(entry.DueDate.AddDays(60));
        Assert.Equal(150_000m, entry.OverdueInterestAmount);
    }

    [Fact]
    public void Cancelling_waives_principal_and_interest()
    {
        Buy(CreditTerms.SeasonEnd(1, 1m, 1.5m), seasonDue: Received.AddMonths(2));
        Accrue(Received.AddMonths(3));
        _ledger.Add(_account.CancelEntry(_entries[0], "Mất mùa", Staff, At));
        Balanced();
        Assert.Equal((0m, DebtEntryStatus.Cancelled), (_account.CurrentBalance, _entries[0].Status));
    }

    [Fact]
    public void Only_a_season_end_debt_moves_to_another_season_and_its_extra_months_cost_the_monthly_rate()
    {
        Buy(CreditTerms.EndOfMonth(1, 1.5m));
        Assert.Throws<DomainException>(() => _entries[0].Rollover(Guid.NewGuid(), _entries[0].DueDate.AddMonths(3), DebtReasonCode.MatMua, "x", Staff));
        _account.CancelEntry(_entries[0], "x", Staff, At);
        _entries.Clear();
        _ledger.Clear();

        Buy(CreditTerms.SeasonEnd(1, 1m, 1.5m), seasonDue: Received.AddMonths(4));
        Accrue(Received.AddMonths(4));
        _entries[0].Rollover(Guid.NewGuid(), Received.AddMonths(6), DebtReasonCode.MatMua, "Mất mùa", Staff);
        Accrue(Received.AddMonths(6));
        Assert.Equal((500_000m, 0m), (_entries[0].InterestAmount, _entries[0].OverdueInterestAmount));
    }

    [Fact]
    public void A_debt_without_a_plan_never_gains_interest()
    {
        var posting = _account.CreateCreditSaleEntry("CN-OLD", DebtEntrySourceType.Pickup, Guid.NewGuid(), Guid.NewGuid(), 5_000_000m, 0, Received, Staff, At);
        _entries.Add(posting.Entry);
        _ledger.Add(posting.Transaction);
        Accrue(Received.AddYears(1));
        Assert.Equal(5_000_000m, _account.CurrentBalance);
    }

    [Theory]
    [InlineData(12, 1_200_000, 12)]
    [InlineData(12, 1_199_999, 9)]
    [InlineData(6, 250_000, 2)]
    [InlineData(6, 199_999, 1)]
    public void Goods_too_small_for_the_chosen_instalments_get_the_largest_number_that_fits(int chosen, int received, int expected)
    {
        var terms = CreditTerms.InInstallments(chosen, 1, 1m, 1.5m).ForReceived(received, Received, null);
        Assert.Equal((CreditPlanType.Installments, expected), (terms.Plan, terms.Installments));
        if (expected > 1) return;
        var only = Assert.Single(CreditInterest.Schedule(terms, received, Received));
        Assert.Equal((Received.AddMonths(1), (decimal)received, 0m), (only.DueDate, only.Principal, only.Interest));
    }

    [Fact]
    public void Goods_received_after_the_season_is_due_are_paid_at_the_end_of_the_month()
    {
        var terms = CreditTerms.SeasonEnd(2, 1m, 1.5m);
        Assert.Equal(CreditPlanType.SeasonEnd, terms.ForReceived(1_000_000m, Received, Received).Plan);
        var late = terms.ForReceived(1_000_000m, Received, Received.AddDays(-1));
        Assert.Equal((CreditPlanType.EndOfMonth, 0m, 1.5m), (late.Plan, late.MonthlyRate, late.OverdueMonthlyRate));
        Assert.Equal(CreditPlanType.EndOfMonth, terms.ForReceived(1_000_000m, Received, null).Plan);
    }
}
