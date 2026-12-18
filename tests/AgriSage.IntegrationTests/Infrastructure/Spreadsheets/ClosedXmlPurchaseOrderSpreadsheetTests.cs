using AgriSage.Application.Features.Inventory;
using AgriSage.Infrastructure.Spreadsheets;
using ClosedXML.Excel;

namespace AgriSage.IntegrationTests.Infrastructure.Spreadsheets;

public sealed class ClosedXmlPurchaseOrderSpreadsheetTests
{
    [Fact]
    public void Order_contains_original_approved_quantities_prices_and_supplier_details()
    {
        var at = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.FromHours(7));
        var plan = new PurchasePlanView(Guid.NewGuid(), Guid.NewGuid(), "Nhà cung cấp", "PARTIALLY_RECEIVED",
            new DateOnly(2026, 12, 10), at,
            [new(Guid.NewGuid(), Guid.NewGuid(), 24, 20, 480, 100, "Phân hữu cơ", "0001", "Bao 20 kg", "kg", 103085m)],
            [], "KH-20261206-0003", "Giao buổi sáng", at, "Người lập", at, Guid.NewGuid(), []);
        var bytes = new ClosedXmlPurchaseOrderSpreadsheet().Create(plan);
        using var book = new XLWorkbook(new MemoryStream(bytes));
        var sheet = book.Worksheet("Nhập hàng");
        var info = book.Worksheet("Thông tin đơn hàng");
        Assert.Equal(plan.PlanNumber, info.Cell("B3").GetString());
        Assert.True(info.Protection.IsProtected);
        Assert.False(info.Cell("B3").Style.Protection.Locked);
        Assert.Equal(XLColor.FromHtml("#EAF3EE"), info.Cell("B3").Style.Fill.BackgroundColor);
        Assert.Equal(XLColor.FromHtml("#134E3B"), info.Cell("B3").Style.Font.FontColor);
        Assert.True(info.Cell("B3").Style.Font.Bold);
        Assert.Equal(plan.SupplierName, info.Cell("B5").GetString());
        Assert.Equal("0001", sheet.Cell("A6").GetString());
        Assert.Equal("Phân hữu cơ", sheet.Cell("B6").GetString());
        Assert.Equal("Bao 20 kg", sheet.Cell("C6").GetString());
        Assert.Equal(24m, sheet.Cell("D6").GetValue<decimal>());
        Assert.Equal(103085m, sheet.Cell("E6").GetValue<decimal>());
        Assert.True(sheet.Cell("E6").Style.Protection.Locked);
        Assert.False(sheet.Cell("I6").Style.Protection.Locked);
        Assert.NotEqual(sheet.Cell("E6").Style.Fill.BackgroundColor, sheet.Cell("I6").Style.Fill.BackgroundColor);
        var reader = new ClosedXmlReceiptSpreadsheet();
        Assert.Empty(reader.Read(new MemoryStream(bytes), 500));
        var header = reader.ReadHeader(new MemoryStream(bytes))!;
        Assert.Equal(plan.PlanNumber, header.PlanNumber);
        Assert.Equal(plan.SupplierName, header.SupplierName);
        Assert.Null(header.ReceivedAt);
        var receiving = book.Worksheet("Nhập hàng");
        Assert.Equal(24, receiving.Cell("D6").GetValue<int>());
        Assert.Equal(5, receiving.Cell("F6").GetValue<int>());
        Assert.Equal(19, receiving.Cell("G6").GetValue<int>());
        receiving.Cell("H6").Value = 2;
        receiving.Cell("I6").Value = 100;
        receiving.Cell("J6").Value = "00001";
        receiving.Cell("L6").Value = new DateTime(2028, 12, 1);
        Assert.Equal(200m, receiving.Cell("M6").GetValue<decimal>());
        using var filled = new MemoryStream();
        book.SaveAs(filled);
        filled.Position = 0;
        var row = Assert.Single(reader.Read(filled, 500));
        Assert.Equal("0001", row.Sku);
        Assert.Equal("2", row.Quantity);
        Assert.Equal("100", row.UnitCost);
        Assert.Equal("00001", row.LotNumber);
        Assert.Equal("2028-12-01", row.ExpiryDate);

        info.Cell("B3").Value = "KH-20261208-0005";
        using var reused = new MemoryStream();
        book.SaveAs(reused);
        reused.Position = 0;
        var reusedHeader = reader.ReadHeader(reused)!;
        Assert.Equal("KH-20261208-0005", reusedHeader.PlanNumber);
        Assert.Equal(plan.SupplierName, reusedHeader.SupplierName);
    }
}
