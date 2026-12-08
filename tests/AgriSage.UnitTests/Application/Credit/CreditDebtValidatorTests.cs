using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Customers;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Payments;
using AgriSage.Application.Features.Reports;
using AgriSage.Domain.Features.Credit.Entities;

namespace AgriSage.UnitTests.Application.Credit;

public sealed class CreditDebtValidatorTests
{
    // Decision 2026-12-01: a credit limit is at most 500,000,000 VND wherever it is set (a Farmer's credit, a tier's
    // default, the customer form), so a few mistyped zeros are refused instead of saved.
    [Theory]
    [InlineData(0, true)] [InlineData(500000000, true)] [InlineData(500000000.01, false)] [InlineData(5000000000, false)]
    public void Credit_limits_stop_at_the_maximum_wherever_they_are_set(decimal limit, bool valid)
    {
        Assert.Equal(500_000_000m, FarmerCreditProfile.MaxCreditLimit);
        Assert.Equal(valid, new CreateCustomerCreditRequestValidator().Validate(new CreateCustomerCreditRequest(CreditLimit: limit)).IsValid);
        Assert.Equal(valid, new CustomerCreditLimitRequestValidator().Validate(new CustomerCreditLimitRequest(limit, "Vụ mới")).IsValid);
        Assert.Equal(valid, new CreditTierRequestValidator().Validate(new CreditTierRequest("REGULAR", "Regular", limit, 30)).IsValid);
        Assert.Equal(valid, new UpdateCreditTierRequestValidator().Validate(new UpdateCreditTierRequest("Regular", limit, 30)).IsValid);
        Assert.Equal(valid, new UpdateCustomerRequestValidator().Validate(new UpdateCustomerRequest { FullName = "A", Email = "a@example.test", CreditLimit = limit }).IsValid);
    }
    [Fact]
    public void An_amount_over_the_maximum_is_explained_with_the_maximum()
    {
        var error = Assert.Single(new CustomerCreditLimitRequestValidator().Validate(new CustomerCreditLimitRequest(5_000_000_000m, "Typo")).Errors);
        Assert.Equal("CreditLimit", error.PropertyName);
        Assert.Equal("The credit limit must be between 0 and 500,000,000 VND, with at most two decimals.", error.ErrorMessage);
    }
    [Theory]
    [InlineData(-1, false)] [InlineData(0, true)] [InlineData(1.001, false)] [InlineData(20000000, true)]
    public void Eligibility_money_is_non_negative_and_exact(decimal amount, bool valid) =>
        Assert.Equal(valid, new CreditEligibilityRequestValidator().Validate(new CreditEligibilityRequest(amount)).IsValid);
    [Theory]
    [InlineData(0)] [InlineData(-1)] [InlineData(1.001)]
    public void Bank_and_adjustment_require_positive_money(decimal amount)
    {
        Assert.False(new BankDebtPaymentRequestValidator().Validate(new BankDebtPaymentRequest(Guid.NewGuid(), amount)).IsValid);
        Assert.False(new DebtAdjustmentRequestValidator().Validate(new DebtAdjustmentRequest(amount, "reason")).IsValid);
    }
    [Fact]
    public void Rejection_and_adjustment_require_a_reason()
    {
        Assert.False(new RejectDebtPaymentRequestValidator().Validate(new RejectDebtPaymentRequest(" ")).IsValid);
        Assert.False(new DebtAdjustmentRequestValidator().Validate(new DebtAdjustmentRequest(1, "")).IsValid);
    }
    [Fact]
    public void Lists_reject_invalid_status_sort_and_dates()
    {
        var v = new DebtEntryListRequestValidator();
        Assert.False(v.Validate(new DebtEntryListRequest { Status = "SETTLED" }).IsValid);
        Assert.False(v.Validate(new DebtEntryListRequest { SortBy = "arbitrary" }).IsValid);
        Assert.False(v.Validate(new DebtEntryListRequest { PageSize = 0 }).IsValid);
        Assert.False(v.Validate(new DebtEntryListRequest { DueFrom = new(2026, 10, 4), DueTo = new(2026, 10, 3) }).IsValid);
        Assert.True(v.Validate(new DebtEntryListRequest { Status = "PAID", SortBy = "DaysOverdue" }).IsValid);
    }
    [Fact]
    public void Collection_reports_reject_inverted_or_excessive_periods()
    {
        var v = new DebtCollectionRequestValidator();
        Assert.False(v.Validate(new DebtCollectionRequest { FromDate = new(2026, 10, 4), ToDate = new(2026, 10, 3) }).IsValid);
        Assert.False(v.Validate(new DebtCollectionRequest { FromDate = new(2025, 1, 1), ToDate = new(2026, 10, 3) }).IsValid);
        Assert.True(v.Validate(new DebtCollectionRequest { FromDate = new(2026, 10, 1), ToDate = new(2026, 10, 4), GroupBy = "METHOD" }).IsValid);
    }
    [Fact]
    public void New_bank_receipts_need_an_explicit_bank_transaction_code_not_just_reference_text()
    {
        var validator = new BankDebtPaymentRequestValidator();
        Assert.False(validator.Validate(new BankDebtPaymentRequest(Guid.NewGuid(), 100m, Reference: "some transfer text")).IsValid);
        Assert.False(validator.Validate(new BankDebtPaymentRequest(Guid.NewGuid(), 100m, BankTransactionCode: "   ")).IsValid);
        Assert.True(validator.Validate(new BankDebtPaymentRequest(Guid.NewGuid(), 100m, BankTransactionCode: "BANK-001")).IsValid);
    }

}
