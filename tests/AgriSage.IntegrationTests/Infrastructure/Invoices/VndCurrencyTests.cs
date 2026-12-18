using AgriSage.Infrastructure.Common;

namespace AgriSage.IntegrationTests.Infrastructure.Invoices;

public class VndCurrencyTests
{
    [Theory]
    [InlineData("3533128.571429", "3.533.129 đ")]
    [InlineData("74195700", "74.195.700 đ")]
    [InlineData("0.49", "0 đ")]
    [InlineData("-0.49", "0 đ")]
    [InlineData("0.5", "1 đ")]
    [InlineData("-0.5", "-1 đ")]
    public void Invoice_display_uses_whole_dong_without_changing_the_decimal(string source, string expected)
    {
        var amount = decimal.Parse(source, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, VndCurrency.FormatCurrency(amount));
        Assert.Equal(decimal.Parse(source, System.Globalization.CultureInfo.InvariantCulture), amount);
    }
}
