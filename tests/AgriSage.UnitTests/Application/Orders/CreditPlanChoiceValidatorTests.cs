using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Orders;

namespace AgriSage.UnitTests.Application.Orders;

public class CreditPlanChoiceValidatorTests
{
    [Theory]
    [InlineData("END_OF_MONTH", null, true, "1-1-1.5", true)]
    [InlineData("SEASON_END", 1, true, "1-1-1.5", true)]
    [InlineData("INSTALLMENTS", 6, true, "1-1-1.5", true)]
    [InlineData("INSTALLMENTS", null, true, "1-1-1.5", false)]
    [InlineData("INSTALLMENTS", 4, true, "1-1-1.5", false)]
    [InlineData("END_OF_MONTH", 3, true, "1-1-1.5", false)]
    [InlineData("END_OF_MONTH", null, false, "1-1-1.5", false)]
    [InlineData("END_OF_MONTH", null, true, "", false)]
    [InlineData("WEEKLY", null, true, "1-1-1.5", false)]
    public void A_choice_names_a_plan_its_count_and_the_consent(string plan, int? count, bool accepted, string key, bool valid) =>
        Assert.Equal(valid, new CreditPlanChoiceValidator().Validate(new CreditPlanChoice(plan, count, accepted, key)).IsValid);

    [Theory]
    [InlineData("CREDIT", true)]
    [InlineData("FULL_PAYMENT", false)]
    [InlineData("COD", false)]
    public void Only_a_credit_checkout_has_a_plan(string settlement, bool valid) =>
        Assert.Equal(valid, new CheckoutRequestValidator().Validate(
            new CheckoutRequest("FARMER_WEB", settlement, "PICKUP", CreditPlan: new("END_OF_MONTH", null, true, "1-1-1.5"))).IsValid);

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(1.5, false)]
    [InlineData(100_000, true)]
    public void A_quote_needs_a_whole_positive_amount(decimal amount, bool valid) =>
        Assert.Equal(valid, new CreditPlanQuoteRequestValidator().Validate(new CreditPlanQuoteRequest(amount)).IsValid);
}
