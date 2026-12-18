using System.Globalization;
using AgriSage.Domain.Features.Credit.Entities;
using AgriSage.Domain.Features.Debt;
using FluentValidation;

namespace AgriSage.Application.Features.Credit;

// A credit limit (a Farmer's own, or a tier's default) is money from 0 to FarmerCreditProfile.MaxCreditLimit with at most
// whole dong. The same rule and message serve every request that sets one, the customer form included.
internal static class CreditMoney
{
    internal static bool Valid(decimal value) =>
        value >= 0 && value <= FarmerCreditProfile.MaxCreditLimit && AgriSage.Domain.Common.CostRounding.IsMoney(value);

    internal static readonly string Message = string.Create(CultureInfo.InvariantCulture,
        $"The credit limit must be between 0 and {FarmerCreditProfile.MaxCreditLimit:#,0} VND, in whole dong.");
}
public sealed class CreateCustomerCreditRequestValidator : AbstractValidator<CreateCustomerCreditRequest>
{
    public CreateCustomerCreditRequestValidator()
    {
        RuleFor(r => r.CreditTierId).NotEqual(Guid.Empty);
        RuleFor(r => r.CreditLimit).Must(v => v is null || CreditMoney.Valid(v.Value)).WithMessage(CreditMoney.Message);
        RuleFor(r => r.Note).MaximumLength(1000);
    }
}
public sealed class CustomerCreditLimitRequestValidator : AbstractValidator<CustomerCreditLimitRequest>
{
    public CustomerCreditLimitRequestValidator()
    {
        RuleFor(r => r.CreditTierId).NotEqual(Guid.Empty);
        RuleFor(r => r.CreditLimit).Must(CreditMoney.Valid).WithMessage(CreditMoney.Message);
        RuleFor(r => r.Reason).NotEmpty().MaximumLength(1000);
    }
}
public sealed class CustomerCreditStatusRequestValidator : AbstractValidator<CustomerCreditStatusRequest>
{
    public CustomerCreditStatusRequestValidator() => RuleFor(r => r.Reason).NotEmpty().MaximumLength(1000);
}
public sealed class CreditTierRequestValidator : AbstractValidator<CreditTierRequest>
{
    internal const string RateMessage = "The interest rate must be between 0 and 1.64 percent a month, with at most two decimals.";

    public CreditTierRequestValidator()
    {
        RuleFor(r => r.Code).NotEmpty().MaximumLength(30);
        RuleFor(r => r.Name).NotEmpty().MaximumLength(100);
        RuleFor(r => r.Description).MaximumLength(500);
        RuleFor(r => r.DefaultCreditLimit).Must(CreditMoney.Valid).WithMessage(CreditMoney.Message);
        RuleFor(r => r.DefaultPaymentTermDays).InclusiveBetween(0, DebtLimits.MaxTermDays);
        RuleFor(r => r.InterestFreeMonths).InclusiveBetween(CreditTerms.MinInterestFreeMonths, CreditTerms.MaxInterestFreeMonths);
        RuleFor(r => r.InterestRates!.MonthlyInterestRate).Must(v => v is null || CreditTerms.IsRate(v.Value))
            .When(r => r.InterestRates is not null).OverridePropertyName("interestRates.monthlyInterestRate").WithMessage(CreditTierRequestValidator.RateMessage);
        RuleFor(r => r.InterestRates!.OverdueMonthlyRate).Must(v => v is null || CreditTerms.IsRate(v.Value))
            .When(r => r.InterestRates is not null).OverridePropertyName("interestRates.overdueMonthlyRate").WithMessage(CreditTierRequestValidator.RateMessage);
    }
}
public sealed class UpdateCreditTierRequestValidator : AbstractValidator<UpdateCreditTierRequest>
{
    public UpdateCreditTierRequestValidator()
    {
        RuleFor(r => r.Name).NotEmpty().MaximumLength(100);
        RuleFor(r => r.Description).MaximumLength(500);
        RuleFor(r => r.DefaultCreditLimit).Must(CreditMoney.Valid).WithMessage(CreditMoney.Message);
        RuleFor(r => r.DefaultPaymentTermDays).InclusiveBetween(0, DebtLimits.MaxTermDays);
        RuleFor(r => r.InterestFreeMonths).InclusiveBetween(CreditTerms.MinInterestFreeMonths, CreditTerms.MaxInterestFreeMonths);
        RuleFor(r => r.InterestRates!.MonthlyInterestRate).Must(v => v is null || CreditTerms.IsRate(v.Value))
            .When(r => r.InterestRates is not null).OverridePropertyName("interestRates.monthlyInterestRate").WithMessage(CreditTierRequestValidator.RateMessage);
        RuleFor(r => r.InterestRates!.OverdueMonthlyRate).Must(v => v is null || CreditTerms.IsRate(v.Value))
            .When(r => r.InterestRates is not null).OverridePropertyName("interestRates.overdueMonthlyRate").WithMessage(CreditTierRequestValidator.RateMessage);
    }
}
