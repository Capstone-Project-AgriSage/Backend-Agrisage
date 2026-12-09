using System.Globalization;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.GoodsReceipts.Import;
using ClosedXML.Excel;

namespace AgriSage.Infrastructure.Spreadsheets;

internal static class ReceiptHeaderSheet
{
    public const string Name = "Thông tin đơn hàng";
    public const string LegacyName = "Thông tin phiếu nhập";

    public static void Write(XLWorkbook book, ReceiptTemplateHeader? header)
    {
        var sheet = book.AddWorksheet(Name);
        sheet.Position = 1;
        VietnameseSpreadsheetStyle.Setup(sheet);
        sheet.Column(1).Width = 32;
        sheet.Column(2).Width = 85;
        VietnameseSpreadsheetStyle.TextLine(sheet, 1, 2, header?.ReplacementReturnId is not null ? "AGRISAGE – YÊU CẦU GIAO BÙ" : header?.PlanNumber is null ? "AGRISAGE – THÔNG TIN NHẬP HÀNG" : "AGRISAGE – ĐƠN ĐẶT HÀNG", true);
        var fields = header?.Fields;
        (int Row, string Label, string Value, bool Editable)[] cells = [
            (3, "Mã kế hoạch", header?.PlanNumber ?? "", header?.PlanNumber is not null && header?.ReplacementReturnId is null),
            (4, "Cửa hàng", header?.StoreName ?? "", false),
            (5, "Nhà cung cấp", header?.SupplierName ?? "", header?.PlanNumber is null && header?.ReplacementReturnId is null),
            (6, "Ngày đặt hàng", header?.OrderedOn?.ToString("dd/MM/yyyy") ?? "", false),
            (7, "Ngày giao dự kiến", header?.ExpectedOn?.ToString("dd/MM/yyyy") ?? "", false),
            (8, "Hình thức nhập", header?.ReplacementReturnId is not null ? "Giao bù" : header?.PlanNumber is null ? "Nhập đột xuất" : "Theo kế hoạch", false),
            (10, "Ngày nhận hàng", "", false),
            (11, "Giờ nhận hàng", "", false),
            (12, "Số hóa đơn", "", true),
            (13, "Ngày hóa đơn", "", true),
            (14, "Mã chứng từ giao hàng", "", true),
            (15, "Ghi chú", fields?.Note ?? "", true),
            (19, "Mã định danh yêu cầu giao bù", header?.ReplacementReturnId?.ToString() ?? "", false),
            (20, "Mã yêu cầu giao bù", header?.ReplacementReturnNumber ?? "", false),
            (21, "Phiếu nhập gốc", header?.OriginalReceiptNumber ?? "", false)
        ];
        VietnameseSpreadsheetStyle.TextLine(sheet, 9, 2, "THÔNG TIN GIAO HÀNG");
        sheet.Cell(9, 1).Style.Font.Bold = true;
        foreach (var (row, label, value, editable) in cells)
        {
            sheet.Cell(row, 1).Value = label;
            sheet.Cell(row, 1).Style.Font.Bold = true;
            var cell = sheet.Cell(row, 2);
            cell.Style.NumberFormat.Format = "@";
            cell.Value = value;
            cell.Style.Alignment.WrapText = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml(editable ? "#FFF9E7" : "#E8EEF0");
            cell.Style.Protection.Locked = !editable;
            sheet.Row(row).Height = row == 15 ? 60 : 30;
        }
        VietnameseSpreadsheetStyle.TextLine(sheet, 17, 2, "Điền ô vàng của đợt giao hiện tại. Để trống ngày, giờ nhận hàng: hệ thống tự ghi khi tạo phiếu.");
        VietnameseSpreadsheetStyle.TextLine(sheet, 18, 2, "Mỗi đợt giao dùng một mã chứng từ riêng; có thể chung hóa đơn. Không có chứng từ: xác nhận đợt mới trên giao diện.");
        sheet.Row(18).Height = 45;
        sheet.Protect();
        sheet.SetTabActive();
    }

    public static ReceiptTemplateFields? Read(XLWorkbook book)
    {
        if (!book.Worksheets.TryGetWorksheet(Name, out var sheet) && !book.Worksheets.TryGetWorksheet(LegacyName, out sheet)) return null;
        var labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in sheet.RowsUsed().Where(row => row.RowNumber() <= 30))
        {
            var label = row.Cell(1).GetString().Trim();
            if (label.Length > 0 && !labels.TryAdd(label, row.RowNumber())) throw Error("Thông tin phiếu có nhãn trùng: " + label);
        }
        int Row(params string[] names) => names.Select(name => labels.GetValueOrDefault(name)).FirstOrDefault(row => row > 0);
        var invoiceRow = Row("Số hóa đơn");
        var invoiceDateRow = Row("Ngày hóa đơn");
        var deliveryRow = Row("Mã chứng từ giao hàng");
        var noteRow = Row("Ghi chú");
        var planRow = Row("Mã kế hoạch");
        var supplierRow = Row("Nhà cung cấp");
        var modeRow = Row("Hình thức nhập");
        string? Text(int row) => row == 0 || sheet.Cell(row, 2).IsEmpty() ? null : sheet.Cell(row, 2).GetString().Trim() is { Length: > 0 } text ? text : null;
        DateOnly? Date(int row)
        {
            if (row == 0) return null;
            var cell = sheet.Cell(row, 2);
            if (cell.DataType == XLDataType.DateTime) return DateOnly.FromDateTime(cell.GetDateTime());
            if (cell.DataType == XLDataType.Number && cell.GetDouble() is >= 1 and < 2958466)
                return DateOnly.FromDateTime(DateTime.FromOADate(cell.GetDouble()));
            var text = Text(row);
            if (text is null) return null;
            return DateOnly.TryParseExact(text, ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date : throw Error($"{sheet.Cell(row, 1).GetString()}: ngày không hợp lệ.");
        }
        // Legacy receiving dates/times are deliberately ignored: only the server owns this timestamp.
        var planNumber = Text(planRow);
        var mode = Text(modeRow);
        var replacementText = Text(Row("Mã định danh yêu cầu giao bù"));
        Guid? replacementId = replacementText is null ? null : Guid.TryParse(replacementText, out var parsed) && parsed != Guid.Empty ? parsed : throw Error("Mã định danh giao bù không hợp lệ.");
        if (mode is not (null or "Theo kế hoạch" or "Nhập đột xuất" or "Giao bù")) throw Error("Hình thức nhập trong file không hợp lệ.");
        if (mode == "Giao bù" && replacementId is null) throw Error("File giao bù thiếu mã yêu cầu gốc.");
        if (replacementId is not null && mode != "Giao bù") throw Error("Hình thức nhập phải là Giao bù khi có mã yêu cầu giao bù.");
        if (mode == "Theo kế hoạch" && planNumber is null) throw Error("Điền mã kế hoạch trong trang Thông tin đơn hàng.");
        if (mode == "Nhập đột xuất" && planNumber is not null) throw Error("Hình thức nhập không khớp với mã kế hoạch trong file.");
        return new(null,
            Text(invoiceRow), Date(invoiceDateRow), Text(deliveryRow), Text(noteRow), planNumber, Text(supplierRow),
            replacementId, Text(Row("Mã yêu cầu giao bù")), Text(Row("Phiếu nhập gốc")));
    }

    private static ValidationException Error(string message) => new(new Dictionary<string, string[]> { ["file"] = [message] });
}
