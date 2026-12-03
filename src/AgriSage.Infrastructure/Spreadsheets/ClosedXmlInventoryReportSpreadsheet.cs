using AgriSage.Application.Features.Reports;
using AgriSage.Application.Features.Inventory;
using ClosedXML.Excel;

namespace AgriSage.Infrastructure.Spreadsheets;

public sealed class ClosedXmlInventoryReportSpreadsheet : IInventoryReportSpreadsheet
{
    public byte[] Export(IReadOnlyList<StockSummaryItem> rows)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Tồn kho");
        VietnameseSpreadsheetStyle.Setup(sheet);
        VietnameseSpreadsheetStyle.TextLine(sheet, 1, 10, "TỒN KHO THEO SẢN PHẨM", true);
        VietnameseSpreadsheetStyle.Header(sheet, 2,
            ["SKU", "Sản phẩm", "Đơn vị cơ sở", "Tồn thực tế", "Đã giữ", "Chưa giữ", "Bán được", "Ngưỡng tối đa", "Số lô", "Giá trị (đ)"]);
        var row = 3;
        foreach (var item in rows)
        {
            sheet.Cell(row, 1).Value = item.Sku;
            sheet.Cell(row, 2).Value = item.ProductName;
            sheet.Cell(row, 3).Value = item.BaseUnit;
            sheet.Cell(row, 4).Value = item.OnHandBaseQuantity;
            sheet.Cell(row, 5).Value = item.ReservedBaseQuantity;
            sheet.Cell(row, 6).Value = item.AvailableBaseQuantity;
            sheet.Cell(row, 7).Value = item.SellableAvailableBaseQuantity;
            if (item.MaxStockLevelBase is { } maximum)
                sheet.Cell(row, 8).Value = maximum;
            sheet.Cell(row, 9).Value = item.LotCount;
            sheet.Cell(row++, 10).Value = item.StockValue;
        }
        sheet.Range(2, 1, Math.Max(2, row - 1), 10).SetAutoFilter();
        sheet.Columns(1, 10).AdjustToContents(12, 38);
        sheet.Column(10).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.MoneyFormat;
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    public byte[] Export(StockCardResponse card)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Thẻ kho");
        VietnameseSpreadsheetStyle.Setup(sheet);
        VietnameseSpreadsheetStyle.TextLine(sheet, 1, 9, $"THẺ KHO – {card.FromDate:dd/MM/yyyy} đến {card.ToDate:dd/MM/yyyy}", true);
        VietnameseSpreadsheetStyle.TextLine(sheet, 2, 9, $"{card.Sku} · {card.ProductName} · {card.BaseUnit}");
        VietnameseSpreadsheetStyle.Header(sheet, 3, ["Ghi sổ lúc", "Phiếu kho", "Loại giao dịch", "Chứng từ gốc",
            "Lô", "Nhập", "Xuất", "Tồn", "Đơn giá vốn (đ)"]);
        sheet.Cell(4, 1).Value = "Tồn đầu kỳ";
        sheet.Cell(4, 8).Value = card.OpeningBaseQuantity;
        var row = 5;
        foreach (var line in card.Lines)
        {
            sheet.Cell(row, 1).Value = line.PostedAt.ToOffset(TimeSpan.FromHours(7)).DateTime;
            sheet.Cell(row, 1).Style.DateFormat.Format = "dd/mm/yyyy hh:mm";
            sheet.Cell(row, 2).Value = line.MovementNumber;
            sheet.Cell(row, 3).Value = line.MovementType switch
            {
                "STOCK_IN" => "Nhập kho",
                "SALE" => "Xuất bán",
                "RETURN_IN" => "Khách trả hàng",
                "ADJUSTMENT_IN" => "Điều chỉnh tăng",
                "ADJUSTMENT_OUT" => "Điều chỉnh giảm",
                "REVERSAL" => "Đảo phiếu",
                _ => "Giao dịch kho"
            };
            sheet.Cell(row, 4).Value = line.Reference?.Number ?? "";
            sheet.Cell(row, 5).Value = line.LotNumber ?? "";
            sheet.Cell(row, 6).Value = line.InBaseQuantity;
            sheet.Cell(row, 7).Value = line.OutBaseQuantity;
            sheet.Cell(row, 8).Value = line.BalanceBaseQuantity;
            sheet.Cell(row++, 9).Value = line.UnitCost;
        }
        sheet.Cell(row, 1).Value = "Cộng phát sinh / tồn cuối";
        sheet.Cell(row, 6).Value = card.TotalInBaseQuantity;
        sheet.Cell(row, 7).Value = card.TotalOutBaseQuantity;
        sheet.Cell(row, 8).Value = card.ClosingBaseQuantity;
        sheet.Range(4, 6, row, 8).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.QuantityFormat;
        sheet.Range(4, 9, row, 9).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.MoneyFormat;
        sheet.Range(row, 1, row, 9).Style.Font.Bold = true;
        sheet.Columns(1, 9).AdjustToContents(14, 36);
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    public byte[] Export(InventoryMovementReportResponse report)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Nhập xuất tồn");
        VietnameseSpreadsheetStyle.Setup(sheet);
        VietnameseSpreadsheetStyle.TextLine(sheet, 1, 13, $"NHẬP XUẤT TỒN – {report.FromDate:dd/MM/yyyy} đến {report.ToDate:dd/MM/yyyy}", true);
        VietnameseSpreadsheetStyle.TextLine(sheet, 2, 13, "Số lượng theo đơn vị cơ sở của từng sản phẩm. Giá trị bằng đồng (VND). Số âm là giảm kho. Xem cách đọc tại trang Hướng dẫn.");
        string[] headers = ["Mã sản phẩm", "Tên sản phẩm", "Đơn vị cơ sở", "Tồn đầu kỳ", "Giá trị đầu kỳ (đ)", "Nhập kho", "Khách trả",
            "Điều chỉnh tăng", "Xuất bán", "Điều chỉnh giảm", "Đảo giao dịch", "Tồn cuối kỳ", "Giá trị cuối kỳ (đ)"];
        VietnameseSpreadsheetStyle.Header(sheet, 3, headers);
        var row = 4;
        foreach (var r in report.Rows) {
            // Text uses Value, never FormulaA1: supplier/product names cannot inject spreadsheet formulas.
            sheet.Cell(row, 1).Value = r.Sku; sheet.Cell(row, 2).Value = r.ProductName; sheet.Cell(row, 3).Value = r.BaseUnit;
            decimal[] values = [r.OpeningQuantity, r.OpeningValue, r.StockIn.Quantity, r.ReturnIn.Quantity,
                r.AdjustmentIn.Quantity, r.Sale.Quantity, r.AdjustmentOut.Quantity, r.Reversal.Quantity,
                r.ClosingQuantity, r.ClosingValue];
            for (var c = 0; c < values.Length; c++) sheet.Cell(row, c + 4).Value = values[c];
            row++;
        }
        sheet.Range(3, 1, Math.Max(3, row - 1), headers.Length).SetAutoFilter();
        sheet.Columns(1, headers.Length).AdjustToContents(8, 45);
        sheet.Column(1).Width = 28; sheet.Column(2).Width = 50; sheet.Column(3).Width = 20;
        sheet.Columns(4, 13).Width = 23;
        if (row > 4)
        {
            sheet.Range(4, 4, row - 1, headers.Length).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.QuantityFormat;
            sheet.Range(4, 5, row - 1, 5).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.MoneyFormat;
            sheet.Range(4, 13, row - 1, 13).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.MoneyFormat;
            sheet.Range(4, 2, row - 1, 2).Style.Alignment.WrapText = true;
            sheet.Rows(4, row - 1).Height = 34;
        }
        // Quantities of different base units cannot be summed into one meaningful total.
        sheet.Cell(row, 1).Value = "Tổng giá trị (đ)";
        sheet.Cell(row, 5).Value = report.Totals.OpeningValue;
        sheet.Cell(row, 13).Value = report.Totals.ClosingValue;
        sheet.Range(row, 1, row, 13).Style.Font.Bold = true;
        sheet.Range(row, 4, row, 13).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.MoneyFormat;
        var guide = book.AddWorksheet("Hướng dẫn");
        VietnameseSpreadsheetStyle.Setup(guide); guide.Columns(1, 3).Width = 45;
        VietnameseSpreadsheetStyle.TextLine(guide, 1, 3, "CÁCH ĐỌC BÁO CÁO NHẬP XUẤT TỒN", true);
        string[] notes = [
            "Kỳ báo cáo ghi theo ngày/tháng/năm trên dòng đầu. Dữ liệu xuất theo bộ lọc ngày, danh mục và từ khóa đã chọn trên màn hình.",
            "Mỗi dòng là một sản phẩm. Các cột số lượng dùng đơn vị cơ sở ở cột C, không phải số thùng hay số bao nhập.",
            "Giá trị đầu kỳ và giá trị cuối kỳ tính bằng đồng (VND). Đây là giá trị tồn kho, không phải giá bán hoặc doanh thu.",
            "Tồn cuối = tồn đầu + nhập kho + khách trả + điều chỉnh tăng + xuất bán + điều chỉnh giảm + đảo giao dịch. Giữ nguyên dấu của từng cột.",
            "Xuất bán và điều chỉnh giảm thường là số âm. Đảo giao dịch có thể tăng hoặc giảm kho tùy giao dịch bị đảo.",
            "Tổng giá trị ở cuối bảng không cộng số lượng các sản phẩm khác đơn vị. Báo cáo không có dữ liệu vẫn hiển thị tiêu đề và tổng giá trị.",
            "File dùng để đọc báo cáo, không dùng làm mẫu nhập hàng. Muốn nhập hàng, tải mẫu tại Phiếu nhập hàng > Nhập từ Excel."
        ];
        for (var i = 0; i < notes.Length; i++)
        { VietnameseSpreadsheetStyle.TextLine(guide, i + 3, 3, notes[i]); guide.Row(i + 3).Height = 42; }
        using var stream = new MemoryStream(); book.SaveAs(stream); return stream.ToArray();
    }
}
