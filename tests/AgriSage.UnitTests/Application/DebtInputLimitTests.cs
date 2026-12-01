using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Debt;
using AgriSage.Domain.Features.Debt;

namespace AgriSage.UnitTests.Application;

public sealed class DebtInputLimitTests
{
    private static UpdateDebtPolicyRequest Policy(int n2 = -7, int n4 = 14, int n5 = 30, int staff = 1, int review = 2,
        int onTime = 2, int? cap = null, int extension = 365) =>
        new(30, new(n2, n4, n5), staff, review, onTime, cap, extension, 0, null);

    [Fact]
    public void The_policy_accepts_the_defaults_and_every_maximum()
    {
        var validator = new UpdateDebtPolicyRequestValidator();
        Assert.True(validator.Validate(Policy()).IsValid);
        Assert.True(validator.Validate(Policy(-365, 364, 365, 10, 10, 10, 365, 1095)).IsValid);
    }

    [Theory]
    [InlineData(-366, 14, 30, 1, 2, 2, null, 365)]
    [InlineData(-7, 366, 367, 1, 2, 2, null, 365)]
    [InlineData(-7, 14, 366, 1, 2, 2, null, 365)]
    [InlineData(-7, 14, 30, 11, 11, 2, null, 365)]
    [InlineData(-7, 14, 30, 1, 11, 2, null, 365)]
    [InlineData(-7, 14, 30, 1, 2, 11, null, 365)]
    [InlineData(-7, 14, 30, 1, 2, 2, 366, 365)]
    [InlineData(-7, 14, 30, 1, 2, 2, null, 1096)]
    public void The_policy_refuses_a_value_above_its_maximum(int n2, int n4, int n5, int staff, int review, int onTime, int? cap, int extension) =>
        Assert.False(new UpdateDebtPolicyRequestValidator().Validate(Policy(n2, n4, n5, staff, review, onTime, cap, extension)).IsValid);

    [Theory]
    [InlineData(0, true)]
    [InlineData(365, true)]
    [InlineData(366, false)]
    [InlineData(int.MaxValue, false)]
    public void A_credit_tier_term_is_at_most_a_year(int days, bool valid)
    {
        Assert.Equal(valid, new CreditTierRequestValidator().Validate(new CreditTierRequest("REGULAR", "Regular", 1, days, null)).IsValid);
        Assert.Equal(valid, new UpdateCreditTierRequestValidator().Validate(new UpdateCreditTierRequest("Regular", 1, days, null)).IsValid);
    }

    [Theory]
    [InlineData(365, true)]
    [InlineData(366, false)]
    public void A_harvest_lasts_at_most_a_year(int days, bool valid)
    {
        var start = new DateOnly(2027, 1, 1);
        var create = new CreateCropSeasonRequest("S1", "Season", start, start.AddDays(days), 30, start.AddDays(-90));
        Assert.Equal(valid, new CreateCropSeasonRequestValidator().Validate(create).IsValid);
    }

    [Theory]
    [InlineData(-1095, true)]
    [InlineData(1095, true)]
    [InlineData(-1096, false)]
    [InlineData(1096, false)]
    public void A_due_date_stays_within_three_years_of_today(int offset, bool valid)
    {
        var today = new DateOnly(2026, 12, 1);
        Assert.Equal(valid, DebtLimits.WithinDueDateRange(today.AddDays(offset), today));
    }
}
