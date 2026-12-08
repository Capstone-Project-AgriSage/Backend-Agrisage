using System.IO.Compression;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.GoodsReceipts.Import;
using AgriSage.Infrastructure.Spreadsheets;
using ClosedXML.Excel;

namespace AgriSage.IntegrationTests.Infrastructure.Spreadsheets;

// The goods receipt template and its reader (F4.3), with real .xlsx files built by ClosedXML, no database.
public class ClosedXmlReceiptSpreadsheetTests
{
    private readonly ClosedXmlReceiptSpreadsheet _spreadsheet = new();

    [Fact]
    public void Quality_columns_round_trip_and_total_only_accepted_goods()
    {
        var bytes = _spreadsheet.CreateTemplate([], new("Supplier"));
        using var book = new XLWorkbook(new MemoryStream(bytes));
        var sheet = book.Worksheet("Nhập hàng");
        sheet.Cell("A6").Value = "SKU"; sheet.Cell("C6").Value = "Bao 20 kg";
        sheet.Cell("H6").Value = 60; sheet.Cell("I6").Value = 100;
        sheet.Cell("N6").Value = 2; sheet.Cell("O6").Value = "Rách bao";
        Assert.Equal(58, sheet.Cell("P6").GetValue<long>());
        Assert.Equal(5800m, sheet.Cell("M6").GetValue<decimal>());
        Assert.False(sheet.Cell("N6").Style.Protection.Locked);
        Assert.True(sheet.Cell("P6").Style.Protection.Locked);
        using var saved = new MemoryStream(); book.SaveAs(saved); saved.Position = 0;
        var row = Assert.Single(_spreadsheet.Read(saved, 500));
        Assert.Equal("2", row.RejectedQuantity);
        Assert.Equal("Rách bao", row.QualityNote);
    }

    [Fact]
    public void Receipt_header_round_trips_and_accepts_excel_dates_and_preserves_leading_zeroes()
    {
        var fields = new ReceiptTemplateFields(new DateTimeOffset(2026, 12, 6, 21, 28, 0, TimeSpan.FromHours(7)),
            "000123", new DateOnly(2026, 12, 5), "000456", "Giao đợt 1");
        var bytes = _spreadsheet.CreateTemplate([], new("Nhà cung cấp", "KH-001", Fields: fields));
        Assert.Equal(new ReceiptTemplateFields(Note: "Giao đợt 1", PlanNumber: "KH-001", SupplierName: "Nhà cung cấp"), _spreadsheet.ReadHeader(new MemoryStream(bytes)));
        using var book = new XLWorkbook(new MemoryStream(bytes));
        var header = book.Worksheet("Thông tin đơn hàng");
        Assert.True(header.Cell("B10").IsEmpty()); Assert.True(header.Cell("B11").IsEmpty());
        Assert.True(header.Cell("B12").IsEmpty()); Assert.True(header.Cell("B13").IsEmpty()); Assert.True(header.Cell("B14").IsEmpty());
        Assert.True(header.Cell("B10").Style.Protection.Locked);
        header.Cell("B12").Value = "000123";
        header.Cell(10, 2).Value = "stale invalid receiving date";
        header.Cell(11, 2).Value = new TimeSpan(9, 30, 0);
        header.Cell(13, 2).Value = "03/12/2026";
        using var stream = new MemoryStream();
        book.SaveAs(stream); stream.Position = 0;
        var read = _spreadsheet.ReadHeader(stream)!;
        Assert.Null(read.ReceivedAt);
        Assert.Equal(new DateOnly(2026, 12, 3), read.SupplierInvoiceDate);
        Assert.Equal("000123", read.SupplierInvoiceNumber);
    }

    [Fact]
    public void Invalid_header_date_is_rejected_and_legacy_workbooks_have_no_header()
    {
        using var legacy = Workbook(book => book.AddWorksheet("Receipt"));
        Assert.Null(_spreadsheet.ReadHeader(legacy));
        using var book = new XLWorkbook(new MemoryStream(_spreadsheet.CreateTemplate([])));
        book.Worksheet("Thông tin đơn hàng").Cell(13, 2).Value = "31/02/2026";
        using var stream = new MemoryStream(); book.SaveAs(stream); stream.Position = 0;
        Assert.Throws<ValidationException>(() => _spreadsheet.ReadHeader(stream));
    }

    [Fact]
    public void Legacy_header_and_receipt_columns_remain_readable_while_receiving_time_is_server_owned()
    {
        using var file = Workbook(book =>
        {
            var input = book.AddWorksheet("Nhập hàng");
            Header(input, "Mã sản phẩm", "Quy cách nhập", "SL kế hoạch", "Đã nhập", "Còn lại", "SL thực nhận", "Giá nhập / quy cách (đ)", "Số lô nhà sản xuất", "Hạn sử dụng", "Ngày sản xuất");
            input.Cell("A2").Value = "0001"; input.Cell("B2").Value = "Bao"; input.Cell("C2").Value = 10;
            input.Cell("F2").Value = 2; input.Cell("G2").Value = 100;
            var header = book.AddWorksheet("Thông tin phiếu nhập");
            string[] names = ["Nhà cung cấp", "Mã kế hoạch", "Ngày nhận hàng", "Giờ nhận hàng", "Số hóa đơn", "Ngày hóa đơn", "Mã chứng từ giao hàng", "Ghi chú"];
            for (var i = 0; i < names.Length; i++) header.Cell(i + 3, 1).Value = names[i];
            header.Cell("B3").Value = "Nhà cung cấp"; header.Cell("B4").Value = "KH-001";
            header.Cell("B5").Value = "06/12/2026"; header.Cell("B6").Value = "09:00";
        });
        Assert.Equal("2", Assert.Single(_spreadsheet.Read(file, 500)).Quantity);
        file.Position = 0;
        var header = _spreadsheet.ReadHeader(file)!;
        Assert.Equal("KH-001", header.PlanNumber);
        Assert.Null(header.ReceivedAt);
    }

    [Fact]
    public void Planned_header_cannot_silently_become_an_unplanned_receipt()
    {
        using var book = new XLWorkbook(new MemoryStream(_spreadsheet.CreateTemplate([], new("Supplier", "KH-001", []))));
        book.Worksheet("Thông tin đơn hàng").Cell("B3").Value = "";
        using var file = new MemoryStream(); book.SaveAs(file); file.Position = 0;
        Assert.Throws<ValidationException>(() => _spreadsheet.ReadHeader(file));
    }

    [Fact]
    public void Planned_and_unplanned_workbooks_share_columns_and_input_validations()
    {
        using var unplanned = new XLWorkbook(new MemoryStream(_spreadsheet.CreateTemplate([])));
        using var planned = new XLWorkbook(new MemoryStream(_spreadsheet.CreateTemplate([], new("Supplier", "KH-1", [new("0001", "Bao", 10, 2, 8, "Product", 100)]))));
        var a = unplanned.Worksheet("Nhập hàng"); var b = planned.Worksheet("Nhập hàng");
        Assert.Equal(a.Row(5).Cells(1,13).Select(c => c.GetString()), b.Row(5).Cells(1,13).Select(c => c.GetString()));
        foreach (var col in new[] { 8, 9, 10, 11, 12 })
        {
            Assert.Equal(a.Cell(6,col).GetDataValidation().InputMessage, b.Cell(6,col).GetDataValidation().InputMessage);
            Assert.Equal(a.Cell(6,col).Style.NumberFormat.Format, b.Cell(6,col).Style.NumberFormat.Format);
            Assert.False(b.Cell(6,col).Style.Protection.Locked);
        }
    }

    private static MemoryStream Workbook(Action<XLWorkbook> fill)
    {
        using var workbook = new XLWorkbook();
        fill(workbook);
        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }

    private static void Header(IXLWorksheet sheet, params string[] names)
    {
        for (var index = 0; index < names.Length; index++)
        {
            sheet.Cell(1, index + 1).Value = names[index];
        }
    }

    private static string FileError(ValidationException exception) => Assert.Single(exception.Errors["file"]);

    [Fact]
    public void The_template_has_the_receipt_header_the_products_and_a_guide_and_reads_as_empty()
    {
        var bytes = _spreadsheet.CreateTemplate(
            [new ReceiptTemplateProduct("SKU-001", "Phân NPK 16-16-8", "Bao 25kg", "8935001", 25, "Kg", true, false)]);

        using (var workbook = new XLWorkbook(new MemoryStream(bytes)))
        {
            Assert.Equal(
                ["Thông tin đơn hàng", ClosedXmlReceiptSpreadsheet.ReceiptSheet, ClosedXmlReceiptSpreadsheet.ProductsSheet, ClosedXmlReceiptSpreadsheet.GuideSheet],
                workbook.Worksheets.Select(sheet => sheet.Name));
            var receipt = workbook.Worksheet(ClosedXmlReceiptSpreadsheet.ReceiptSheet);
            Assert.Equal("Mã sản phẩm", receipt.Cell(5, 1).GetString());
            Assert.Equal("Giá nhập thực tế (đ)", receipt.Cell(5, 9).GetString());
            Assert.Equal("dd/mm/yyyy", receipt.Cell(6, 12).Style.NumberFormat.Format);
            Assert.Equal("@", receipt.Cell(6, 10).Style.NumberFormat.Format);
            Assert.Contains("Số lô", receipt.Cell(6, 10).GetDataValidation().InputTitle);
            var products = workbook.Worksheet(ClosedXmlReceiptSpreadsheet.ProductsSheet);
            Assert.Equal("SKU-001", products.Cell(2, 1).GetString());
            Assert.Equal("Bao 25kg", products.Cell(2, 3).GetString());
            Assert.Equal("8935001", products.Cell(2, 4).GetString());
            Assert.Equal("Có", products.Cell(2, 7).GetString());
            Assert.Equal("Không", products.Cell(2, 8).GetString());
        }

        Assert.Empty(_spreadsheet.Read(new MemoryStream(bytes), 500));
    }

    [Fact]
    public void Vietnamese_input_is_read_directly_with_excel_row_numbers_and_no_example_rows()
    {
        using var book = new XLWorkbook(new MemoryStream(_spreadsheet.CreateTemplate(
            [new("0012", "Sản phẩm", "Thùng 40 chai", "00012", 40, "Chai", true, true)])));
        var sheet = book.Worksheet(ClosedXmlReceiptSpreadsheet.ReceiptSheet);
        sheet.Cell(6, 1).Value = "0012"; sheet.Cell(6, 3).Value = "Thùng 40 chai";
        sheet.Cell(6, 8).Value = 2; sheet.Cell(6, 9).Value = 3200000.50m;
        sheet.Cell(6, 10).Value = "0001-LOT"; sheet.Cell(6, 12).Value = new DateTime(2028, 6, 30);
        sheet.Cell(6, 11).Value = "30/06/2026";
        using var stream = new MemoryStream(); book.SaveAs(stream); stream.Position = 0;
        var line = Assert.Single(_spreadsheet.Read(stream, 500));
        Assert.Equal(new ReceiptSheetRow(6, "0012", "Thùng 40 chai", "2", "3200000.5", "0001-LOT", "2028-06-30", "30/06/2026"), line);
    }

    [Fact]
    public void All_500_input_rows_are_supported_and_extra_rows_are_rejected()
    {
        using var book = new XLWorkbook(new MemoryStream(_spreadsheet.CreateTemplate([])));
        var sheet = book.Worksheet(ClosedXmlReceiptSpreadsheet.ReceiptSheet);
        for (var row = 6; row <= 505; row++) sheet.Cell(row, 1).Value = $"SKU-{row}";
        using var stream = new MemoryStream(); book.SaveAs(stream); stream.Position = 0;
        var rows = _spreadsheet.Read(stream, 500);
        Assert.Equal(500, rows.Count); Assert.Equal(505, rows[^1].RowNumber);
        sheet.Cell(506, 1).Value = "OVER-LIMIT";
        using var over = new MemoryStream(); book.SaveAs(over); over.Position = 0;
        Assert.Throws<ValidationException>(() => _spreadsheet.Read(over, 500));
    }

    [Fact]
    public void Vietnamese_headers_without_accents_and_reordered_columns_are_supported()
    {
        using var stream = Workbook(book =>
        {
            var sheet = book.AddWorksheet("Nhập hàng");
            Header(sheet, "Gia nhap / quy cach (d)", "So luong nhan", "Ma san pham", "Quy cach nhap");
            sheet.Cell(2, 1).Value = 0; sheet.Cell(2, 2).Value = 1;
            sheet.Cell(2, 3).Value = "00012"; sheet.Cell(2, 4).Value = "Chai";
        });
        var line = Assert.Single(_spreadsheet.Read(stream, 500));
        Assert.Equal("0", line.UnitCost); Assert.Equal("00012", line.Sku);
    }

    [Fact]
    public void Empty_catalog_and_large_catalog_templates_open_and_remain_empty()
    {
        foreach (var count in new[] { 0, 5000 })
        {
            var products = Enumerable.Range(0, count).Select(i => new ReceiptTemplateProduct(
                $"SKU-{i:D5}", "=1+1", "Quy cách nhập", null, 1, "Chai", true, true)).ToArray();
            var bytes = _spreadsheet.CreateTemplate(products);
            Assert.True(bytes.Length < ReceiptImportRules.MaxFileBytes);
            using var book = new XLWorkbook(new MemoryStream(bytes));
            Assert.False(book.Worksheet(ClosedXmlReceiptSpreadsheet.ProductsSheet).Cell(2, 2).HasFormula);
            if (count > 0)
                Assert.Equal("=MaSanPhamNhapHang", book.Worksheet(ClosedXmlReceiptSpreadsheet.ReceiptSheet).Cell(6, 1).GetDataValidation().Value);
            Assert.Empty(_spreadsheet.Read(new MemoryStream(bytes), 500));
        }
    }

    [Fact]
    public void Rows_are_read_as_text_whatever_the_column_order_cell_types_and_formulas()
    {
        using var file = Workbook(workbook =>
        {
            var sheet = workbook.AddWorksheet("Receipt");
            Header(sheet, "Unit Cost", "sku", "Note", "PACKAGING", "quantity", "Lot_Number", "Expiry Date", "ManufactureDate");
            sheet.Cell(2, 1).Value = 240000.5;
            sheet.Cell(2, 2).Value = "  0012 ";
            sheet.Cell(2, 3).Value = "ignored column";
            sheet.Cell(2, 4).Value = "Bao 25kg";
            sheet.Cell(2, 5).FormulaA1 = "2*5";
            sheet.Cell(2, 6).Value = 20261001;
            sheet.Cell(2, 7).Value = new DateTime(2027, 1, 31);
            sheet.Cell(2, 8).Value = "15/09/2026";
            // Row 3 is empty and skipped; row 4 only has a value in an unknown column and is skipped too.
            sheet.Cell(4, 3).Value = "just a note";
            sheet.Cell(5, 2).Value = "SKU-2";
            sheet.Cell(5, 1).Value = 0.1 + 0.2;
        });

        var rows = _spreadsheet.Read(file, 500);

        Assert.Equal(2, rows.Count);
        Assert.Equal(new ReceiptSheetRow(2, "0012", "Bao 25kg", "10", "240000.5", "20261001", "2027-01-31", "15/09/2026"), rows[0]);
        Assert.Equal(5, rows[1].RowNumber);
        Assert.Equal("SKU-2", rows[1].Sku);
        Assert.Equal("0.3", rows[1].UnitCost);
        Assert.Null(rows[1].Quantity);
    }

    [Fact]
    public void The_sheet_named_Receipt_is_used_even_when_it_is_not_the_first_one()
    {
        using var file = Workbook(workbook =>
        {
            Header(workbook.AddWorksheet("Notes"), "Anything");
            var receipt = workbook.AddWorksheet("Receipt");
            Header(receipt, "SKU", "Packaging", "Quantity", "UnitCost");
            receipt.Cell(2, 1).Value = "SKU-9";
        });

        Assert.Equal("SKU-9", Assert.Single(_spreadsheet.Read(file, 500)).Sku);
    }

    [Fact]
    public void A_missing_required_column_is_named()
    {
        using var file = Workbook(workbook => Header(workbook.AddWorksheet("Receipt"), "SKU", "Quantity"));

        var message = FileError(Assert.Throws<ValidationException>(() => _spreadsheet.Read(file, 500)));

        Assert.Contains("Packaging", message);
        Assert.Contains("UnitCost", message);
    }

    [Fact]
    public void More_rows_than_allowed_are_refused()
    {
        using var file = Workbook(workbook =>
        {
            var sheet = workbook.AddWorksheet("Receipt");
            Header(sheet, ReceiptSheetColumns.All.ToArray());
            for (var row = 2; row <= 5; row++)
            {
                sheet.Cell(row, 1).Value = $"SKU-{row}";
            }
        });

        Assert.Contains("more than 3 rows", FileError(Assert.Throws<ValidationException>(() => _spreadsheet.Read(file, 3))));
    }

    [Fact]
    public void Files_that_are_not_xlsx_workbooks_are_refused_without_details()
    {
        var notZip = new MemoryStream("SKU,Packaging\nA,B"u8.ToArray());
        Assert.Contains("not a valid .xlsx", FileError(Assert.Throws<ValidationException>(() => _spreadsheet.Read(notZip, 500))));

        var zipButNotWorkbook = new MemoryStream();
        using (var zip = new ZipArchive(zipButNotWorkbook, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("hello.txt").Open());
            writer.Write("hello");
        }

        zipButNotWorkbook.Position = 0;
        Assert.Contains(
            "not a valid .xlsx", FileError(Assert.Throws<ValidationException>(() => _spreadsheet.Read(zipButNotWorkbook, 500))));
    }
}
