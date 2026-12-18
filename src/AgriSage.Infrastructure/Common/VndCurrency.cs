using System.Globalization;

namespace AgriSage.Infrastructure.Common;

/// <summary>Display only. Accounting and inventory retain their decimal values.</summary>
public static class VndCurrency
{
    public static string FormatCurrency(decimal value) =>
        decimal.Round(value, 0, MidpointRounding.AwayFromZero)
            .ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) + " đ";
}
