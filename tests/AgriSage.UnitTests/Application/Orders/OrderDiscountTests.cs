using AgriSage.Application.Features.Orders;
using AgriSage.Application.Common.Exceptions;
namespace AgriSage.UnitTests.Application.Orders;
public class OrderDiscountTests
{
    [Theory]
    [InlineData("PERCENT", 5, 5225)]
    [InlineData("AMOUNT", 275, 5225)]
    public void Calculates_discount_from_listed_price(string type, decimal value, decimal expected) =>
        Assert.Equal(expected, OrderDiscounts.Apply(5500, new(type, value, "Giữ chân khách hàng"), 5));
    [Theory]
    [InlineData("PERCENT", 5.01)]
    [InlineData("AMOUNT", 275.01)]
    [InlineData("PERCENT", 100)]
    [InlineData("AMOUNT", 5500)]
    [InlineData("PERCENT", -1)]
    [InlineData("OTHER", 1)]
    public void Rejects_excessive_or_invalid_discount(string type, decimal value) =>
        Assert.Throws<BusinessRuleException>(() => OrderDiscounts.Apply(5500, new(type, value, "Reason"), 5));
    [Fact]
    public void Requires_reason_and_obeys_zero_limit()
    {
        Assert.Throws<BusinessRuleException>(() => OrderDiscounts.Apply(5500, new("PERCENT", 1, " "), 5));
        Assert.Throws<BusinessRuleException>(() => OrderDiscounts.Apply(5500, new("AMOUNT", 1, "Reason"), 0));
    }
    [Fact]
    public void Does_not_round_up_beyond_the_configured_ceiling() =>
        Assert.Equal(31.67m, OrderDiscounts.Apply(33.33m, new("PERCENT", 5, "Reason"), 5));
}
