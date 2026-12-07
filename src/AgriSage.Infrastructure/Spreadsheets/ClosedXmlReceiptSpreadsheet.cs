using System.Globalization;
using System.IO.Compression;
using System.Text;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.GoodsReceipts.Import;
using ClosedXML.Excel;

namespace AgriSage.Infrastructure.Spreadsheets;

// Native Vietnamese sheets use an instruction block and a row-5 header. Legacy English Receipt sheets remain
// supported. Application contracts keep their canonical column keys and actual visible Excel row numbers.
public sealed class ClosedXmlReceiptSpreadsheet : IReceiptSpreadsheet
{
    public const string ReceiptSheet = "Nhập hàng";
    public const int HeaderRow = 5;
    internal static readonly string[] VietnameseHeaders = ["Mã sản phẩm", "Quy cách nhập", "Số lượng nhận", "Giá nhập / quy cách (đ)", "Số lô nhà sản xuất", "Hạn sử dụng", "Ngày sản xuất"];
    public const string ProductsSheet = "Sản phẩm";
    public const string GuideSheet = "Hướng dẫn";

    // A 2 MB .xlsx is a zip; the declared uncompressed sizes are checked before ClosedXML expands it (zip bomb guard
    // for honest headers; the endpoint is staff-only and rate limited).
    private const long MaxUncompressedBytes = 50L * 1024 * 1024;
    private const int MaxZipEntries = 500;

    public IReadOnlyList<ReceiptSheetRow> Read(Stream content, int maxRows)
    {
        EnsureReasonableZip(content);

        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(content);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw FileError("The file is not a valid .xlsx workbook. Download the template and fill it in.");
        }

        using (workbook)
        {
            var sheet = workbook.Worksheets.TryGetWorksheet(ReceiptSheet, out var named) ? named
                : workbook.Worksheets.TryGetWorksheet("Receipt", out var legacy) ? legacy : workbook.Worksheet(1);
            var headers = Enumerable.Range(1, 10).Select(row => new { Row = row, Columns = MapHeader(sheet, row) }).ToList();
            var header = headers.FirstOrDefault(h => ReceiptSheetColumns.Required.All(h.Columns.ContainsKey))
                ?? headers.MaxBy(h => h.Columns.Count)!;
            var headerRow = header.Row;
            var columns = header.Columns;
            var missing = ReceiptSheetColumns.Required.Where(column => !columns.ContainsKey(column)).ToList();
            if (missing.Count > 0)
            {
                throw FileError($"Trang '{sheet.Name}' thiếu cột: {string.Join(", ", missing)}. Giữ nguyên tiêu đề mẫu trong 10 dòng đầu.");
            }

            var rows = new List<ReceiptSheetRow>();
            foreach (var row in sheet.RowsUsed().Where(row => row.RowNumber() > headerRow))
            {
                string? Text(string column) => columns.TryGetValue(column, out var index) ? CellText(row.Cell(index)) : null;

                var line = new ReceiptSheetRow(
                    row.RowNumber(),
                    Text(ReceiptSheetColumns.Sku),
                    Text(ReceiptSheetColumns.Packaging),
                    Text(ReceiptSheetColumns.Quantity),
                    Text(ReceiptSheetColumns.UnitCost),
                    Text(ReceiptSheetColumns.LotNumber),
                    Text(ReceiptSheetColumns.ExpiryDate),
                    Text(ReceiptSheetColumns.ManufactureDate), Text(ReceiptSheetColumns.RejectedQuantity), Text(ReceiptSheetColumns.QualityNote));

                if (columns.TryGetValue("PlannedQuantity", out var plannedColumn) && CellText(row.Cell(plannedColumn)) is not null &&
                    line is { Quantity: null, UnitCost: null, LotNumber: null, ExpiryDate: null, ManufactureDate: null, RejectedQuantity: null, QualityNote: null })
                {
                    continue;
                }

                if (line is { Sku: null, Packaging: null, Quantity: null, UnitCost: null, LotNumber: null, ExpiryDate: null, ManufactureDate: null, RejectedQuantity: null, QualityNote: null })
                {
                    continue;
                }

                if (rows.Count == maxRows)
                {
                    throw FileError($"The file has more than {maxRows} rows; split it into several receipts.");
                }

                rows.Add(line);
            }

            return rows;
        }
    }

    public byte[] CreateTemplate(IReadOnlyList<ReceiptTemplateProduct> products, ReceiptTemplateHeader? header = null) =>
        VietnameseReceiptTemplateWriter.Create(products, header);

    public ReceiptTemplateFields? ReadHeader(Stream content)
    {
        EnsureReasonableZip(content);
        using var book = new XLWorkbook(content);
        return ReceiptHeaderSheet.Read(book);
    }

    private static void EnsureReasonableZip(Stream content)
    {
        try
        {
            using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count > MaxZipEntries || zip.Entries.Sum(entry => entry.Length) > MaxUncompressedBytes)
            {
                throw FileError("The workbook is too large once unpacked.");
            }
        }
        catch (InvalidDataException)
        {
            throw FileError("The file is not a valid .xlsx workbook. Download the template and fill it in.");
        }

        content.Position = 0;
    }

    // Header name → column number, matching ignoring case, spaces, underscores and dashes; the first occurrence wins.
    private static Dictionary<string, int> MapHeader(IXLWorksheet sheet, int headerRow)
    {
        var known = ReceiptSheetColumns.All.ToDictionary(Normalize, column => column);
        for (var i = 0; i < VietnameseHeaders.Length; i++)
            known[Normalize(VietnameseHeaders[i])] = ReceiptSheetColumns.All[i];
        string[][] aliases = [["SKU", "Mã hàng"], ["Packaging", "Quy cách"], ["Quantity", "Số lượng", "SL nhận"],
            ["UnitCost", "Giá nhập", "Đơn giá nhập", "Đơn giá", "Giá nhập thực tế (đ)", "Giá nhập thực tế"],
            ["LotNumber", "Số lô"], ["ExpiryDate", "Hạn dùng", "HSD"], ["ManufactureDate", "NSX"]];
        foreach (var alias in aliases)
            foreach (var label in alias.Skip(1)) known[Normalize(label)] = alias[0];
        known[Normalize("SL kế hoạch")] = "PlannedQuantity";
        known[Normalize("SL đặt")] = "PlannedQuantity";
        known[Normalize("SL thực nhận")] = ReceiptSheetColumns.Quantity;
        // New quality templates intentionally use a distinct quantity heading. Old servers reject
        // the file instead of silently posting rejected goods as accepted stock.
        known[Normalize("Thực nhận (gồm hàng lỗi)")] = ReceiptSheetColumns.Quantity;
        known[Normalize("SL lỗi / hỏng")] = ReceiptSheetColumns.RejectedQuantity;
        known[Normalize("Số lượng lỗi")] = ReceiptSheetColumns.RejectedQuantity;
        known[Normalize("Ghi chú chất lượng")] = ReceiptSheetColumns.QualityNote;
        var columns = new Dictionary<string, int>();

        foreach (var cell in sheet.Row(headerRow).CellsUsed())
        {
            if (known.TryGetValue(Normalize(CellText(cell) ?? ""), out var column))
            {
                columns.TryAdd(column, cell.Address.ColumnNumber);
            }
        }

        return columns;
    }

    private static string Normalize(string header) =>
        new(header.Normalize(NormalizationForm.FormD)
            .Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c))
            .Select(c => c is 'đ' or 'Đ' ? 'd' : char.ToLowerInvariant(c)).ToArray());

    private static string? CellText(IXLCell cell)
    {
        // A formula is evaluated by ClosedXML (files saved by Excel also carry the cached result, used as fallback).
        XLCellValue value;
        try
        {
            value = cell.Value;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            try
            {
                value = cell.CachedValue;
            }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                return "#ERROR";
            }
        }

        switch (value.Type)
        {
            case XLDataType.Blank:
                return null;
            case XLDataType.Text:
                var text = value.GetText().Trim();
                return text.Length == 0 ? null : text;
            case XLDataType.Number:
                var number = value.GetNumber();
                // decimal(double) keeps 15 significant digits, so 0.1 + 0.2 reads as 0.3.
                return Math.Abs(number) < 7.9e27
                    ? new decimal(number).ToString(CultureInfo.InvariantCulture)
                    : number.ToString("R", CultureInfo.InvariantCulture);
            case XLDataType.DateTime:
                return DateOnly.FromDateTime(value.GetDateTime()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case XLDataType.Boolean:
                return value.GetBoolean() ? "TRUE" : "FALSE";
            case XLDataType.TimeSpan:
                return value.GetTimeSpan().ToString("c", CultureInfo.InvariantCulture);
            default:
                return "#ERROR";
        }
    }

    private static ValidationException FileError(string message) =>
        new(new Dictionary<string, string[]> { ["file"] = [message] });
}
