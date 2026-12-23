using AgriSage.Application.Features.Debt;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;

namespace AgriSage.UnitTests.Domain.Features.Debt;

public class ManualDebtEvidenceTests
{
    private static readonly DateOnly Day = new(2026, 12, 23);
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Opening_debt_requires_evidence_and_preserves_original_date_without_backdating_ledger()
    {
        var account = new DebtAccount(Guid.NewGuid(), Guid.NewGuid());
        Assert.Throws<DomainException>(() => account.CreateManualAdjustmentEntry("DE-X", 2_000_000, Day,
            Guid.NewGuid(), Now, incurredOn: Day.AddYears(-2), isOpeningDebt: true));
        Assert.Equal(0, account.CurrentBalance);
        var posting = account.CreateManualAdjustmentEntry("DE-1", 2_000_000, Day, Guid.NewGuid(), Now,
            incurredOn: Day.AddYears(-2), isOpeningDebt: true, proofFileUrl: "https://example.test/proof.png");
        Assert.Equal(Day.AddYears(-2), posting.Entry.IncurredOn);
        Assert.True(posting.Entry.IsOpeningDebt);
        Assert.Equal("https://example.test/proof.png", posting.Entry.ProofFileUrl);
        Assert.Equal(Now, posting.Transaction.OccurredAt);
        Assert.Equal(2_000_000, account.CurrentBalance);
        Assert.Null(posting.Entry.PlanType);
    }

    [Fact]
    public void Manual_interest_entries_have_independent_rates_and_start_dates_and_accrue_only_once()
    {
        var account = new DebtAccount(Guid.NewGuid(), Guid.NewGuid());
        DebtEntry Add(string number, decimal principal, decimal rate, DateOnly start) => account.CreateManualAdjustmentEntry(
            number, principal, Day.AddMonths(2), Guid.NewGuid(), Now,
            plan: new(CreditTerms.SeasonEnd(0, rate, 0), 1, start.AddDays(-1)), incurredOn: Day.AddYears(-1)).Entry;
        var a = Add("DE-1", 1_000_000, 1, Day);
        var b = Add("DE-2", 2_000_000, 0.5m, Day);
        var future = Add("DE-3", 3_000_000, 1.5m, Day.AddDays(1));
        var postings = account.AccrueInterest([a, b, future], Day, Now);
        Assert.Equal(2, postings.Count);
        Assert.Equal(10_000, a.InterestOutstanding);
        Assert.Equal(10_000, b.InterestOutstanding);
        Assert.Equal(0, future.InterestOutstanding);
        Assert.Equal(6_020_000, account.CurrentBalance);
        Assert.Empty(account.AccrueInterest([a, b, future], Day, Now));
    }

    [Fact]
    public void Request_requires_review_balance_original_date_and_valid_interest_terms()
    {
        var validator = new ManualDebtEntryRequestValidator();
        var valid = new ManualDebtEntryRequest(2_000_000, Day, "Đối chiếu sổ cũ", IncurredOn: Day.AddYears(-1),
            IsOpeningDebt: true, ProofFileUrl: "https://example.test/proof.png", ExpectedBalance: 10_205_000);
        Assert.True(validator.Validate(valid).IsValid);
        Assert.False(validator.Validate(valid with { ProofFileUrl = null }).IsValid);
        Assert.False(validator.Validate(valid with { IncurredOn = null }).IsValid);
        Assert.False(validator.Validate(valid with { ExpectedBalance = null }).IsValid);
        Assert.False(validator.Validate(valid with { ChargeInterest = true }).IsValid);
        Assert.False(validator.Validate(valid with { ChargeInterest = true, InterestStartsOn = Day, MonthlyInterestRate = 1.65m }).IsValid);
        Assert.True(validator.Validate(valid with { ChargeInterest = true, InterestStartsOn = Day, MonthlyInterestRate = 1 }).IsValid);
        Assert.False(validator.Validate(valid with { MonthlyInterestRate = 1 }).IsValid);
    }
}
