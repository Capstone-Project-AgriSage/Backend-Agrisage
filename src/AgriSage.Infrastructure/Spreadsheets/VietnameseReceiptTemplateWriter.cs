using AgriSage.Application.Features.GoodsReceipts.Import;
using ClosedXML.Excel;

namespace AgriSage.Infrastructure.Spreadsheets;

internal static class VietnameseReceiptTemplateWriter
{
    public static byte[] Create(IReadOnlyList<ReceiptTemplateProduct> products, ReceiptTemplateHeader? header)
    {
        using var book = new XLWorkbook();
        var input = book.AddWorksheet(ClosedXmlReceiptSpreadsheet.ReceiptSheet);
        var reference = book.AddWorksheet(ClosedXmlReceiptSpreadsheet.ProductsSheet);
        var guide = book.AddWorksheet(ClosedXmlReceiptSpreadsheet.GuideSheet);
        foreach (var sheet in book.Worksheets) VietnameseSpreadsheetStyle.Setup(sheet);
        var planLines = header?.PlanLines;
        var planned = planLines is not null;
        var offset = planned ? 3 : 0;
        var lastColumn = 7 + offset;
        var quantityColumn = 3 + offset;
        var costColumn = 4 + offset;
        var lotColumn = 5 + offset;
        double[] widths = planned ? [28, 25, 16, 16, 16, 18, 26, 26, 20, 20] : [28, 25, 18, 26, 26, 20, 20];
        for (var i = 0; i < widths.Length; i++) input.Column(i + 1).Width = widths[i];
        for (var i = 0; i < 7; i++) guide.Column(i + 1).Width = widths[i];
        VietnameseSpreadsheetStyle.TextLine(input, 1, lastColumn, planned ? "AGRISAGE – NHẬP HÀNG THEO KẾ HOẠCH"
            : "AGRISAGE – MẪU NHẬP HÀNG TỪ NHÀ CUNG CẤP", true);
        VietnameseSpreadsheetStyle.TextLine(input, 2, lastColumn, planned
            ? $"Kế hoạch {header!.PlanNumber} · Nhà cung cấp {header.SupplierName}"
            : header?.SupplierName is { } supplier ? $"Nhà cung cấp {supplier} · Chọn mã và quy cách tại trang Sản phẩm."
            : "Điền từ dòng 6. Chọn đúng cặp mã sản phẩm và quy cách tại trang Sản phẩm. Xem ví dụ tại trang Hướng dẫn.");
        VietnameseSpreadsheetStyle.TextLine(input, 3, lastColumn, planned
            ? "Điền ô màu vàng. Bỏ trống dòng chưa nhận. Nhiều lô: dùng dòng trống bên dưới, nhập lại mã sản phẩm và quy cách cho từng lô."
            : "Ngày: gõ 2028-06-30 (30/06/2028). Giá: gõ 80000, không gõ 80.000đ. Số lô: chép trên bao bì.");
        var standard = ClosedXmlReceiptSpreadsheet.VietnameseHeaders;
        string[] headers = planned ? [standard[0], standard[1], "SL kế hoạch", "Đã nhập", "Còn lại", "SL thực nhận", .. standard.Skip(3)] : standard;
        VietnameseSpreadsheetStyle.Header(input, ClosedXmlReceiptSpreadsheet.HeaderRow, headers);

        var last = ClosedXmlReceiptSpreadsheet.HeaderRow + ReceiptImportRules.MaxRows;
        input.Range(6, 1, last, lastColumn).Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF9E7");
        input.Range(6, 1, last, lastColumn).Style.Protection.Locked = false;
        input.Rows(6, last).Height = 25;
        foreach (var column in new[] { 1, 2, lotColumn }) input.Range(6, column, last, column).Style.NumberFormat.Format = "@";
        input.Range(6, quantityColumn, last, quantityColumn).Style.NumberFormat.Format = "0";
        input.Range(6, costColumn, last, costColumn).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.MoneyFormat;
        input.Range(6, lotColumn + 1, last, lotColumn + 2).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.DateFormat;
        input.SheetView.FreezeColumns(1);
        if (planLines is not null)
        {
            var quantities = input.Range(6, 3, last, 5);
            quantities.Style.Protection.Locked = true;
            quantities.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF0");
            quantities.Style.NumberFormat.Format = "0.######";
            for (var index = 0; index < planLines.Count; index++)
            {
                var line = planLines[index];
                var row = index + 6;
                input.Cell(row, 1).Value = line.Sku;
                input.Cell(row, 2).Value = line.Packaging;
                input.Cell(row, 3).Value = (double)line.Ordered;
                input.Cell(row, 4).Value = (double)line.Received;
                input.Cell(row, 5).Value = (double)line.Remaining;
                var referenceCells = input.Range(row, 1, row, 2);
                referenceCells.Style.Protection.Locked = true;
                referenceCells.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF0");
            }
            input.Protect();
        }

        string[] productHeaders = ["Mã sản phẩm", "Tên sản phẩm", "Quy cách nhập", "Mã vạch", "Số đơn vị cơ sở / quy cách", "Đơn vị cơ sở", "Bắt buộc số lô", "Bắt buộc hạn dùng"];
        VietnameseSpreadsheetStyle.Header(reference, 1, productHeaders);
        double[] productWidths = [28, 58, 25, 20, 24, 20, 20, 20];
        for (var i = 0; i < productWidths.Length; i++) reference.Column(i + 1).Width = productWidths[i];
        reference.Columns(1, 4).Style.NumberFormat.Format = "@";
        for (var i = 0; i < products.Count; i++)
        {
            var p = products[i]; var row = i + 2;
            reference.Cell(row, 1).Value = p.Sku; reference.Cell(row, 2).Value = p.ProductName;
            reference.Cell(row, 3).Value = p.Packaging; reference.Cell(row, 4).Value = p.Barcode ?? "";
            reference.Cell(row, 5).Value = p.ConversionToBase; reference.Cell(row, 6).Value = p.BaseUnit;
            reference.Cell(row, 7).Value = p.RequiresLotTracking ? "Có" : "Không";
            reference.Cell(row, 8).Value = p.RequiresExpiryDate ? "Có" : "Không";
            reference.Row(row).Height = 34;
        }
        reference.Column(2).Style.Alignment.WrapText = true;
        if (products.Count > 0)
        {
            reference.Range(1, 1, products.Count + 1, 8).SetAutoFilter();
            reference.Range(2, 1, products.Count + 1, 1).AddToNamed("MaSanPhamNhapHang");
            reference.Range(2, 3, products.Count + 1, 3).AddToNamed("QuyCachNhapHang");
            input.Range(6, 1, last, 1).CreateDataValidation().List("=MaSanPhamNhapHang");
            input.Range(6, 2, last, 2).CreateDataValidation().List("=QuyCachNhapHang");
        }
        Prompt(input.Range(6, 1, last, 1), "Mã sản phẩm", "Chọn mã có sẵn và đối chiếu quy cách cùng dòng tại trang Sản phẩm.");
        Prompt(input.Range(6, 2, last, 2), "Quy cách nhập", "Chọn đúng quy cách của mã sản phẩm. Giá và số lượng tính theo quy cách này.");
        Prompt(input.Range(6, quantityColumn, last, quantityColumn), "Số lượng nhận", "Nhập số nguyên từ 1. Nhận 2 thùng thì nhập 2, không nhập số chai.").WholeNumber.EqualOrGreaterThan(1);
        var costCell = input.Cell(6, costColumn).Address.ToStringRelative();
        Prompt(input.Range(6, costColumn, last, costColumn), "Giá nhập / quy cách", "Giá mua 1 chai/bao/thùng đã chọn. Gõ 80000 cho 80.000 đồng.")
            .Custom($"AND(ISNUMBER({costCell}),{costCell}>=0,{costCell}=ROUND({costCell},2))");
        Prompt(input.Range(6, lotColumn, last, lotColumn), "Số lô nhà sản xuất", "Chép LOT / Batch / Số lô trên bao bì, giữ cả số 0 đầu. Không dùng số hóa đơn.").TextLength.EqualOrLessThan(100);
        foreach (var column in new[] { lotColumn + 1, lotColumn + 2 })
            Prompt(input.Range(6, column, last, column), column == lotColumn + 1 ? "Hạn sử dụng" : "Ngày sản xuất", "Gõ năm-tháng-ngày, ví dụ 2028-06-30 = ngày 30 tháng 6 năm 2028.");

        WriteGuide(guide, products);
        input.SetTabActive();
        using var stream = new MemoryStream(); book.SaveAs(stream); return stream.ToArray();
    }

    private static IXLDataValidation Prompt(IXLRange range, string title, string message)
    {
        var validation = range.GetDataValidation() ?? range.CreateDataValidation();
        validation.IgnoreBlanks = true; validation.ShowInputMessage = true;
        validation.InputTitle = title; validation.InputMessage = message;
        validation.ShowErrorMessage = true; validation.ErrorStyle = XLErrorStyle.Stop;
        validation.ErrorTitle = "Dữ liệu chưa đúng"; validation.ErrorMessage = message;
        return validation;
    }

    private static void WriteGuide(IXLWorksheet sheet, IReadOnlyList<ReceiptTemplateProduct> products)
    {
        VietnameseSpreadsheetStyle.TextLine(sheet, 1, 7, "HƯỚNG DẪN ĐIỀN PHIẾU NHẬP HÀNG", true);
        VietnameseSpreadsheetStyle.TextLine(sheet, 2, 7, "Ví dụ chỉ minh họa cách điền, không tự nhập vào kho. Giá và số lô ví dụ không phải dữ liệu thực tế.");
        VietnameseSpreadsheetStyle.Header(sheet, 4, ClosedXmlReceiptSpreadsheet.VietnameseHeaders);
        var example = products.FirstOrDefault();
        sheet.Cell(5, 1).Value = example?.Sku ?? "MA-SAN-PHAM";
        sheet.Cell(5, 2).Value = example?.Packaging ?? "Quy cách nhập";
        sheet.Cell(5, 3).Value = 2; sheet.Cell(5, 4).Value = 80000;
        sheet.Cell(5, 5).Value = "VD-LO-001";
        sheet.Cell(5, 6).Value = new DateTime(2035, 6, 30);
        sheet.Cell(5, 7).Value = new DateTime(2026, 6, 30);
        sheet.Range("D5").Style.NumberFormat.Format = VietnameseSpreadsheetStyle.MoneyFormat;
        sheet.Range("F5:G5").Style.NumberFormat.Format = VietnameseSpreadsheetStyle.DateFormat;
        sheet.Row(5).Height = 30;
        VietnameseSpreadsheetStyle.TextLine(sheet, 7, 7, "Ví dụ: 2 quy cách × 80.000đ/quy cách = 160.000đ. Chọn chai: giá 1 chai. Chọn thùng: giá 1 thùng.");
        string[][] sections = [
            ["NGÀY THÁNG NĂM", "Gõ năm-tháng-ngày, ví dụ 2028-06-30 = ngày 30 tháng 6 năm 2028. Ô ngày hiển thị dd/mm/yyyy. Không chỉ ghi tháng/năm. Văn bản 30/06/2028 cũng được chấp nhận."],
            ["GIÁ NHẬP / QUY CÁCH", "Giá mua của 1 quy cách đang chọn, không phải giá bán hay tổng tiền. 80.000 đồng: gõ 80000. Không gõ dấu phân cách hàng nghìn hoặc chữ đ. Tối đa 2 số lẻ, dấu chấm nếu nhập dạng văn bản."],
            ["SỐ LÔ NHÀ SẢN XUẤT", "Chép đúng LOT / Batch / Số lô in trên bao bì. VD-LO-001 chỉ là ví dụ, phải thay bằng số lô thật. Giữ số 0 đầu. Không dùng mã sản phẩm hay số hóa đơn thay thế."],
            ["HẠN DÙNG VÀ NGÀY SẢN XUẤT", "Số lô, hạn dùng bắt buộc khi trang Sản phẩm ghi Có. Không nhận hàng hết hạn. Ngày sản xuất có thể trống, nếu nhập thì không sau hôm nay hay sau hạn dùng."],
            ["MÃ HÀNG, QUY CÁCH VÀ SỐ LƯỢNG", "Chọn đúng cặp mã sản phẩm và quy cách trên cùng dòng tại trang Sản phẩm. Nhận 2 thùng thì nhập 2. Các lô hoặc hạn dùng khác nhau ghi thành các dòng riêng."],
            ["CÁCH TẢI FILE", "Điền tại trang Nhập hàng từ dòng 6. Mã sản phẩm, quy cách, số lượng và giá luôn bắt buộc cho dòng có hàng. Tối đa 500 dòng, 2 MB. Nhà cung cấp và hóa đơn chọn trên màn hình tải file."],
            ["KIỂM TRA VÀ XÁC NHẬN", "Lưu .xlsx, bấm Kiểm tra file để xem lỗi theo đúng số dòng trong Excel. Một dòng lỗi thì toàn bộ lần nhập không được lưu. Tạo phiếu nháp xong phải Xác nhận nhập kho mới cộng tồn."]
        ];
        var row = 9;
        foreach (var section in sections)
        {
            VietnameseSpreadsheetStyle.TextLine(sheet, row, 7, section[0]);
            sheet.Range(row, 1, row, 7).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8F2E8");
            sheet.Cell(row, 1).Style.Font.Bold = true;
            VietnameseSpreadsheetStyle.TextLine(sheet, row + 1, 7, section[1]); sheet.Row(row + 1).Height = 42;
            row += 2;
        }
    }
}
