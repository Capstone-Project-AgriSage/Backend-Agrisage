using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Debt;

namespace AgriSage.UnitTests.Application.Credit;

public sealed class CreditInterestPolicyValidatorTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("0", true)]
    [InlineData("1.64", true)]
    [InlineData("1.65", false)]
    [InlineData("-0.01", false)]
    [InlineData("1.005", false)]
    public void Rates_stay_below_the_legal_limit(string? text, bool valid)
    {
        var rate = text is null ? (decimal?)null : decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var request = new UpdateDebtPolicyRequest(30, new(-7, 14, 30), 1, 2, 2, null, 365, 0);
        var validator = new UpdateDebtPolicyRequestValidator();
        Assert.Equal(valid, validator.Validate(request with { MonthlyInterestRate = rate }).IsValid);
        Assert.Equal(valid, validator.Validate(request with { OverdueMonthlyRate = rate }).IsValid);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void A_tier_gives_zero_to_three_interest_free_months(int months, bool valid)
    {
        Assert.Equal(valid, new CreditTierRequestValidator().Validate(new CreditTierRequest("VIP", "VIP", 0, 30, InterestFreeMonths: months)).IsValid);
        Assert.Equal(valid, new UpdateCreditTierRequestValidator().Validate(new UpdateCreditTierRequest("VIP", 0, 30, InterestFreeMonths: months)).IsValid);
        Assert.True(new UpdateCreditTierRequestValidator().Validate(new UpdateCreditTierRequest("VIP", 0, 30)).IsValid);
    }
}
