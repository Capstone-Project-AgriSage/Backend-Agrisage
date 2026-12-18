using AgriSage.Domain.Common;
namespace AgriSage.UnitTests.Domain.Features.Inventory;
public class PurchasePriceRoundingTests
{
    [Theory]
    [InlineData(60388.76, 60000)]
    [InlineData(60500, 61000)]
    [InlineData(275, 1000)]
    [InlineData(0, 0)]
    public void Purchase_prices_are_rounded_to_thousands_without_creating_free_stock(decimal input, decimal expected)
        => Assert.Equal(expected, CostRounding.RoundPurchasePrice(input));
}
