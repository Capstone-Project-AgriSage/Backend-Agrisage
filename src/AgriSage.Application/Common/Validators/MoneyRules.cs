using FluentValidation;

namespace AgriSage.Application.Common.Validators;

public static class MoneyRules
{
    // Inputs are whole dong; only the Backend rounds computed monetary amounts.
    public static IRuleBuilderOptions<T, decimal> MustBeMoney<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.GreaterThanOrEqualTo(0)
            .Must(AgriSage.Domain.Common.CostRounding.IsMoney)
            .WithMessage("An amount must be whole VND within the supported range.");
}
