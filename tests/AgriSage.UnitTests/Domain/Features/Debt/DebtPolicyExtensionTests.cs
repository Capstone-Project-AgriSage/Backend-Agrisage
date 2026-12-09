using AgriSage.Application.Features.Debt;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Debt.Entities;

namespace AgriSage.UnitTests.Domain.Features.Debt;

public sealed class DebtPolicyExtensionTests
{
    [Theory]
    [InlineData(null, null, true)]
    [InlineData(1, 1, true)]
    [InlineData(1095, 365, true)]
    [InlineData(0, 15, false)]
    [InlineData(1096, 15, false)]
    [InlineData(15, 0, false)]
    [InlineData(15, 366, false)]
    public void New_settings_are_optional_bounded_and_validated_before_any_mutation(int? extension, int? warning, bool valid)
    {
        var request = new UpdateDebtPolicyRequest(45, new(-7, 14, 30), 1, 2, 2, null, 365, 0,
            MaxExtensionDaysPerRollover: extension, CreditSuspensionWarningDays: warning);
        Assert.Equal(valid, new UpdateDebtPolicyRequestValidator().Validate(request).IsValid);
        var policy = new StoreDebtPolicy(Guid.NewGuid());
        void Update() => policy.Update(45, DebtReminderOffsets.Default, 1, 2, 2, null, 365, extension, warning);
        if (valid)
        {
            Update();
            Assert.Equal(extension, policy.MaxExtensionDaysPerRollover);
            Assert.Equal(warning, policy.CreditSuspensionWarningDays);
        }
        else
        {
            Assert.Throws<DomainException>(Update);
            Assert.Equal(30, policy.DefaultGraceDays);
            Assert.Null(policy.MaxExtensionDaysPerRollover);
        }
    }

    [Fact]
    public void Rollover_cap_uses_the_current_due_date_and_accepts_the_exact_boundary()
    {
        var policy = new StoreDebtPolicy(Guid.NewGuid());
        var due = new DateOnly(2026, 12, 9);
        Assert.False(policy.ExceedsRolloverExtension(due, due.AddDays(100)));
        policy.Update(30, DebtReminderOffsets.Default, 1, 2, 2, null, 365, 15, 15);
        Assert.False(policy.ExceedsRolloverExtension(due, due.AddDays(15)));
        Assert.True(policy.ExceedsRolloverExtension(due, due.AddDays(16)));
    }
}
