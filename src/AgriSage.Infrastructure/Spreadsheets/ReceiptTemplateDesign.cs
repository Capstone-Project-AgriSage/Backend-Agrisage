using AgriSage.Application.Features.GoodsReceipts.Import;
using ClosedXML.Excel;

namespace AgriSage.Infrastructure.Spreadsheets;

// Receipt-only presentation, matching the supplied four-sheet design without changing the import contract.
internal static class ReceiptTemplateDesign
{
    private const string Dark = "#134E3B", Green = "#216B50", Pale = "#EAF3EE", Grey = "#F0F3F2";
    private const string Ink = "#20382E", Muted = "#53675E", Yellow = "#FFF3CF", Brown = "#8A5715";

    public static void Apply(XLWorkbook book, ReceiptTemplateHeader? header, int productCount)
    {
        foreach (var sheet in book.Worksheets)
        {
            var used = sheet.RangeUsed()!;
            used.Style.Font.FontName = "Calibri";
            used.Style.Font.FontSize = 11;
            used.Style.Font.FontColor = Color(Ink);
            used.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            sheet.ShowGridLines = false;
        }
        Information(book.Worksheet(ReceiptHeaderSheet.Name));
        Receiving(book.Worksheet(ClosedXmlReceiptSpreadsheet.ReceiptSheet), header);
        Products(book.Worksheet(ClosedXmlReceiptSpreadsheet.ProductsSheet), productCount);
        Guide(book.Worksheet(ClosedXmlReceiptSpreadsheet.GuideSheet));
    }

    private static void Information(IXLWorksheet sheet)
    {
        sheet.Column(1).Width = 32.5;
        sheet.Column(2).Width = 71.88;
        Title(sheet.Range("A1:B1")); sheet.Row(1).Height = 46;
        sheet.Range("A2:B2").Merge().FirstCell().Value = "01  /  THÔNG TIN KẾ HOẠCH   •   Màu vàng: cần điền  |  Màu xám: hệ thống quản lý";
        Band(sheet.Range("A2:B2"), Pale, Green); sheet.Row(2).Height = 29;
        foreach (var row in Enumerable.Range(3, 13).Where(row => row != 9).Concat(Enumerable.Range(19, 3)))
        {
            var label = sheet.Cell(row, 1);
            Band(label.AsRange(), Grey, Muted);
            var value = sheet.Cell(row, 2);
            var editable = !value.Style.Protection.Locked;
            Band(value.AsRange(), row == 3 ? Pale : editable ? Yellow : row is 10 or 11 or >= 19 ? Grey : Pale, editable ? Brown : Ink, false);
            sheet.Range(row, 1, row, 2).Style.Alignment.WrapText = true;
            BottomRule(sheet.Range(row, 1, row, 2));
            sheet.Row(row).Height = row == 15 ? 42 : row >= 19 ? 34 : 30;
        }
        sheet.Row(3).Height = 34;
        sheet.Cell("B3").Style.Font.FontSize = 14;
        sheet.Cell("B3").Style.Font.Bold = true;
        sheet.Cell("B3").Style.Font.FontColor = Color(Dark);
        sheet.Cell("B14").Style.Font.FontSize = 12;
        sheet.Cell("B14").Style.Font.Bold = true;
        Band(sheet.Range("A9:B9"), Green, "#FFFFFF"); sheet.Row(9).Height = 32;
        sheet.Range("A9:B9").Style.Font.FontSize = 13;
        sheet.Row(14).Height = 32;
        sheet.Row(16).Height = 9;
        foreach (var row in new[] { 17, 18 })
        {
            Band(sheet.Range(row, 1, row, 2), Pale, Green, false);
            sheet.Range(row, 1, row, 2).Style.Alignment.WrapText = true;
            sheet.Row(row).Height = 36;
        }
    }

    private static void Receiving(IXLWorksheet sheet, ReceiptTemplateHeader? header)
    {
        Widths(sheet, [15.63, 32.5, 14.38, 9, 12.25, 9, 9.38, 13.13, 13.75, 14.38, 12.5, 12.5, 16.5, 10.63, 19.38, 9.38]);
        Title(sheet.Range("A1:P1")); sheet.Row(1).Height = 44;
        Band(sheet.Range("A2:P2"), Pale, Dark); sheet.Row(2).Height = 29;
        sheet.Range("A2:P2").Style.Font.FontSize = 12;
        sheet.Range("A3:P3").Style.Font.FontColor = Color(Muted); sheet.Row(3).Height = 30;
        sheet.Cell("A3").Value = "Ô vàng: nhập dữ liệu đợt giao (H:L, N:O). Ô xanh/xám: tham khảo hoặc tự tính. Mỗi lô một dòng; chỉ hàng đạt được nhập kho.";
        (string Range, string Label, string Fill)[] groups = [
            ("A4:C4", "01  /  SẢN PHẨM", Green), ("D4:G4", "02  /  KẾ HOẠCH", Green),
            ("H4:L4", "03  /  THỰC GIAO", Brown), ("M4:P4", "04  /  KIỂM NHẬN & KẾT QUẢ", Green)];
        foreach (var (address, label, fill) in groups)
        {
            var range = sheet.Range(address).Merge();
            range.FirstCell().Value = label;
            Band(range, fill, "#FFFFFF");
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }
        sheet.Row(4).Height = 28;
        Band(sheet.Range("A5:P5"), Dark, "#FFFFFF"); sheet.Row(5).Height = 48;
        foreach (var address in new[] { "H5:L5", "N5:O5" }) Band(sheet.Range(address), "#A16B25", "#FFFFFF");
        var last = ClosedXmlReceiptSpreadsheet.HeaderRow + ReceiptImportRules.MaxRows;
        var body = sheet.Range(6, 1, last, 16);
        Band(body, Grey, Ink, false);
        body.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        body.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        body.Style.Border.InsideBorderColor = Color("#DCE5E0");
        sheet.Range(6, 1, last, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
        sheet.Rows(6, last).Height = 24;
        foreach (var address in new[] { $"H6:L{last}", $"N6:O{last}" }) Band(sheet.Range(address), Yellow, Ink, false);
        foreach (var column in new[] { 13, 16 }) Band(sheet.Range(6, column, last, column), Pale, Dark);
        foreach (var column in new[] { 5, 9, 13 }) sheet.Range(6, column, last, column).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.MoneyFormat;
        // Product/packaging inputs on extra rows retain the same unlock rules as the existing template.
        for (var row = 6; row <= last; row++)
            foreach (var column in new[] { 1, 3 })
                if (!sheet.Cell(row, column).Style.Protection.Locked) sheet.Cell(row, column).Style.Fill.BackgroundColor = Color(Yellow);
        var lines = header?.PlanLines ?? [];
        for (var index = 0; index < lines.Count; index++)
        {
            var row = index + 6;
            Band(sheet.Range(row, 1, row, 3), Pale, Dark, false);
            sheet.Range(row, 1, row, 16).Style.Alignment.WrapText = true;
            sheet.Range(row, 4, row, 7).Style.Font.Bold = true;
            foreach (var column in new[] { 4, 6, 7 })
            {
                var value = sheet.Cell(row, column).GetValue<decimal>();
                sheet.Cell(row, column).Style.NumberFormat.Format = value == decimal.Truncate(value) ? "0" : "0.######";
            }
            sheet.Row(row).Height = Math.Max(42, Math.Ceiling((lines[index].ProductName?.Length ?? 0) / 36d) * 14 + 4);
        }
        sheet.PageSetup.SetRowsToRepeatAtTop(1, 5);
    }

    private static void Products(IXLWorksheet sheet, int count)
    {
        Widths(sheet, [18.13, 37.5, 16.25, 18.13, 18.13, 14.38, 15, 15]);
        Band(sheet.Range("A1:H1"), Dark, "#FFFFFF"); sheet.Row(1).Height = 44;
        if (count == 0) return;
        var body = sheet.Range(2, 1, count + 1, 8);
        Band(body, Grey, Ink, false); BottomRule(body);
        body.Style.Alignment.WrapText = true;
        sheet.Rows(2, count + 1).Height = 32;
        sheet.PageSetup.SetRowsToRepeatAtTop(1, 1);
    }

    private static void Guide(IXLWorksheet sheet)
    {
        Widths(sheet, [18.75, 16.25, 13.75, 16.88, 18.75, 15.63, 15.63]);
        Title(sheet.Range("A1:G1")); sheet.Row(1).Height = 44;
        Band(sheet.Range("A2:G2"), Pale, Green, false); sheet.Row(2).Height = 32;
        Band(sheet.Range("A4:G4"), Green, "#FFFFFF"); sheet.Row(4).Height = 44;
        Band(sheet.Range("A5:G5"), Yellow, Ink, false);
        sheet.Cell("D5").Style.NumberFormat.Format = "#,##0\" đ\"";
        Band(sheet.Range("A7:G7"), Pale, Green); sheet.Row(7).Height = 35;
        var last = sheet.LastRowUsed()!.RowNumber();
        for (var row = 9; row <= last; row += 2)
        {
            Band(sheet.Range(row, 1, row, 7), Green, "#FFFFFF"); sheet.Row(row).Height = 26;
            Band(sheet.Range(row + 1, 1, row + 1, 7), Pale, Ink, false);
            var length = sheet.Cell(row + 1, 1).GetString().Length;
            sheet.Row(row + 1).Height = Math.Max(43, Math.Ceiling(length / 140d) * 15 + 8);
        }
    }

    private static void Widths(IXLWorksheet sheet, double[] widths)
    {
        for (var index = 0; index < widths.Length; index++) sheet.Column(index + 1).Width = widths[index];
    }
    private static XLColor Color(string value) => XLColor.FromHtml(value);
    private static void Title(IXLRange range)
    {
        Band(range, Dark, "#FFFFFF"); range.Style.Font.FontSize = 20;
    }
    private static void Band(IXLRange range, string fill, string text, bool bold = true)
    {
        range.Style.Fill.BackgroundColor = Color(fill);
        range.Style.Font.FontColor = Color(text);
        range.Style.Font.Bold = bold;
    }
    private static void BottomRule(IXLRange range)
    {
        range.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        range.Style.Border.BottomBorderColor = Color("#DCE5E0");
    }
}
