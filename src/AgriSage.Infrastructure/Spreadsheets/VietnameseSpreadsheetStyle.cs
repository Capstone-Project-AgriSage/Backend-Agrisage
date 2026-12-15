using ClosedXML.Excel;

namespace AgriSage.Infrastructure.Spreadsheets;

internal static class VietnameseSpreadsheetStyle
{
    public const string MoneyFormat = "[>=0.5]#,##0\" đ\";[<=-0.5]-#,##0\" đ\";\"0 đ\"";
    public const string QuantityFormat = "#,##0.##";
    public const string DateFormat = "dd/mm/yyyy";

    public static void Setup(IXLWorksheet sheet)
    {
        sheet.Style.Font.FontName = "Arial";
        sheet.Style.Font.FontSize = 11;
        sheet.Style.Font.FontColor = XLColor.FromHtml("#173528");
        sheet.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.ShowGridLines = false;
    }

    public static void Header(IXLWorksheet sheet, int row, IReadOnlyList<string> labels)
    {
        for (var i = 0; i < labels.Count; i++) sheet.Cell(row, i + 1).Value = labels[i];
        var range = sheet.Range(row, 1, row, labels.Count);
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#176337");
        range.Style.Font.FontColor = XLColor.White;
        range.Style.Font.Bold = true;
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        range.Style.Alignment.WrapText = true;
        sheet.Row(row).Height = 38;
        sheet.SheetView.FreezeRows(row);
    }

    public static void TextLine(IXLWorksheet sheet, int row, int columns, string text, bool title = false)
    {
        var range = sheet.Range(row, 1, row, columns).Merge();
        range.FirstCell().Value = text;
        range.Style.Alignment.WrapText = true;
        if (title) { range.Style.Font.Bold = true; range.Style.Font.FontSize = 16; }
        sheet.Row(row).Height = title ? 32 : 30;
    }
}
