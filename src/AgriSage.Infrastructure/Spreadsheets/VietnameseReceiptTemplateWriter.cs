using AgriSage.Application.Features.GoodsReceipts.Import;
using ClosedXML.Excel;

namespace AgriSage.Infrastructure.Spreadsheets;

internal static class VietnameseReceiptTemplateWriter
{
    internal static readonly string[] Headers = ["Mã sản phẩm", "Tên sản phẩm", "Quy cách nhập", "SL đặt", "Giá đặt (đ)", "Đã nhận", "Còn lại", "Thực nhận (gồm hàng lỗi)", "Giá nhập thực tế (đ)", "Số lô", "NSX", "HSD", "Thành tiền hàng đạt (đ)", "SL lỗi / hỏng", "Ghi chú chất lượng", "SL đạt"];

    public static byte[] Create(IReadOnlyList<ReceiptTemplateProduct> products, ReceiptTemplateHeader? header)
    {
        using var book = new XLWorkbook();
        var input = book.AddWorksheet(ClosedXmlReceiptSpreadsheet.ReceiptSheet);
        var reference = book.AddWorksheet(ClosedXmlReceiptSpreadsheet.ProductsSheet);
        var guide = book.AddWorksheet(ClosedXmlReceiptSpreadsheet.GuideSheet);
        foreach (var sheet in book.Worksheets) VietnameseSpreadsheetStyle.Setup(sheet);
        var planLines = header?.PlanLines;
        var planned = planLines is not null;
        const int lastColumn = 16, quantityColumn = 8, costColumn = 9, lotColumn = 10;
        double[] widths = [28, 45, 25, 16, 24, 16, 16, 18, 26, 26, 20, 20, 28, 18, 45, 18];
        for (var i = 0; i < widths.Length; i++) input.Column(i + 1).Width = widths[i];
        double[] guideWidths = [28, 25, 18, 26, 26, 20, 20];
        for (var i = 0; i < guideWidths.Length; i++) guide.Column(i + 1).Width = guideWidths[i];
        VietnameseSpreadsheetStyle.TextLine(input, 1, lastColumn, header?.ReplacementReturnId is not null ? "AGRISAGE – YÊU CẦU GIAO BÙ KIÊM NHẬN HÀNG" : planned ? "AGRISAGE – ĐƠN ĐẶT HÀNG KIÊM NHẬN HÀNG" : "AGRISAGE – NHẬP HÀNG ĐỘT XUẤT", true);
        VietnameseSpreadsheetStyle.TextLine(input, 2, lastColumn, header?.ReplacementReturnId is not null ? $"Giao bù {header.ReplacementReturnNumber} · Phiếu nhập gốc {header.OriginalReceiptNumber} · Nhà cung cấp: {header.SupplierName}." : planned ? $"Kế hoạch {header!.PlanNumber}. Nhà cung cấp: {header.SupplierName}."
            : "Điền nhà cung cấp tại trang Thông tin đơn hàng. Chọn đúng mã sản phẩm và quy cách tại trang Sản phẩm.");
        VietnameseSpreadsheetStyle.TextLine(input, 3, lastColumn, "Mỗi lô một dòng. Thực nhận = đạt + lỗi. Điền H:L và N:O. Hàng lỗi chờ xử lý, không cộng tồn hoặc tính tiền nhập.");
        VietnameseSpreadsheetStyle.Header(input, ClosedXmlReceiptSpreadsheet.HeaderRow, Headers);
        var last = ClosedXmlReceiptSpreadsheet.HeaderRow + ReceiptImportRules.MaxRows;
        input.Range(6, 1, last, lastColumn).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF0");
        input.Range(6, quantityColumn, last, 12).Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF9E7");
        input.Range(6, quantityColumn, last, 12).Style.Protection.Locked = false;
        input.Range(6, 14, last, 15).Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF9E7");
        input.Range(6, 14, last, 15).Style.Protection.Locked = false;
        input.Range(6, 14, last, 14).Style.NumberFormat.Format = "0";
        input.Range(6, 16, last, 16).Style.NumberFormat.Format = "0";
        input.Rows(6, last).Height = 34;
        input.Column(2).Style.Alignment.WrapText = true;
        foreach (var column in new[] { 1, 3, lotColumn }) input.Range(6, column, last, column).Style.NumberFormat.Format = "@";
        input.Range(6, 4, last, 4).Style.NumberFormat.Format = "0.######";
        input.Range(6, 6, last, 7).Style.NumberFormat.Format = "0.######";
        input.Range(6, quantityColumn, last, quantityColumn).Style.NumberFormat.Format = "0";
        foreach (var column in new[] { 5, costColumn, 13 }) input.Range(6, column, last, column).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.MoneyFormat;
        input.Range(6, 11, last, 12).Style.NumberFormat.Format = VietnameseSpreadsheetStyle.DateFormat;
        input.SheetView.FreezeColumns(3);
        var prefilled = planLines?.Count ?? 0;
        for (var row = 6; row <= last; row++)
        {
            input.Cell(row, 16).FormulaA1 = $"IF(H{row}=\"\",\"\",H{row}-N{row})";
            input.Cell(row, 13).FormulaA1 = $"IF(OR(H{row}=\"\",I{row}=\"\"),\"\",(H{row}-N{row})*I{row})";
            if (row - 6 < prefilled)
            {
                var line = planLines![row - 6];
                input.Cell(row, 1).Value = line.Sku;
                input.Cell(row, 2).Value = line.ProductName ?? products.FirstOrDefault(p => p.Sku == line.Sku)?.ProductName ?? "";
                input.Cell(row, 3).Value = line.Packaging;
                input.Cell(row, 4).Value = line.Ordered;
                if (line.EstimatedUnitCost is { } cost) input.Cell(row, 5).Value = cost;
                input.Cell(row, 6).Value = line.Received;
                input.Cell(row, 7).Value = line.Remaining;
            }
            else
            {
                foreach (var column in new[] { 1, 3 })
                {
                    input.Cell(row, column).Style.Protection.Locked = false;
                    input.Cell(row, column).Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF9E7");
                }
                if (products.Count > 0) input.Cell(row, 2).FormulaA1 = $"IF(A{row}=\"\",\"\",IFERROR(VLOOKUP(A{row},'Sản phẩm'!$A$2:$H${products.Count + 1},2,FALSE),\"\"))";
            }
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
            input.Range(6, 3, last, 3).CreateDataValidation().List("=QuyCachNhapHang");
        }
        Prompt(input.Range(6, 1, last, 1), "Mã sản phẩm", "Đối chiếu mã và quy cách cùng dòng tại trang Sản phẩm; khi tách lô, chép mã của dòng đặt hàng.");
        Prompt(input.Range(6, 3, last, 3), "Quy cách nhập", "Số lượng và giá tính cho một quy cách. Khi tách lô, chép đúng quy cách của dòng đặt hàng.");
        Prompt(input.Range(6, quantityColumn, last, quantityColumn), "Số lượng nhận", "Nhập số nguyên từ 1. Nhận 2 thùng thì nhập 2, không nhập số chai.").WholeNumber.EqualOrGreaterThan(1);
        Prompt(input.Range(6, costColumn, last, costColumn), "Giá nhập thực tế", "Giá mua 1 quy cách, không âm, tối đa 2 số lẻ. Gõ 80000 cho 80.000 đồng.").Custom("AND(COUNT(I6)=1,I6>=0,I6=ROUND(I6,2))");
        Prompt(input.Range(6, lotColumn, last, lotColumn), "Số lô nhà sản xuất", "Chép đúng số lô, giữ số 0 đầu. Không dùng số hóa đơn thay số lô.").TextLength.EqualOrLessThan(100);
        Prompt(input.Range(6, 14, last, 14), "Số lượng lỗi", "Số nguyên từ 0 đến số lượng thực nhận. Để trống nếu không có hàng lỗi.").Custom("AND(COUNT(N6)=1,N6=INT(N6),N6>=0,N6<=H6)");
        Prompt(input.Range(6, 15, last, 15), "Ghi chú chất lượng", "Mô tả lỗi và cách giữ hàng để chờ xử lý, tối đa 500 ký tự.").TextLength.EqualOrLessThan(500);
        foreach (var column in new[] { 11, 12 }) Prompt(input.Range(6, column, last, column), column == 11 ? "Ngày sản xuất" : "Hạn sử dụng", "Dùng ngày Excel hoặc dd/MM/yyyy, yyyy-MM-dd. Không nhận hàng hết hạn; NSX không sau ngày nhận hay HSD.");
        input.Protect();
        input.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        input.PageSetup.FitToPages(1, 0);
        WriteGuide(guide, products);
        ReceiptHeaderSheet.Write(book, header);
        ReceiptTemplateDesign.Apply(book, header, products.Count);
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
            ["CÁCH TẢI FILE", "Điền tại trang Nhập hàng từ dòng 6 và trang Thông tin đơn hàng. Mã sản phẩm, quy cách, số lượng và giá luôn bắt buộc cho dòng có hàng. Tối đa 500 dòng, 2 MB. Kế hoạch và nhà cung cấp được đọc từ trang Thông tin đơn hàng; mẫu cũ vẫn nhận thông tin từ biểu mẫu API."],
            ["KIỂM TRA VÀ XÁC NHẬN", "Chọn hoặc kéo thả .xlsx để tự kiểm tra. Một dòng lỗi thì không tạo phiếu. Phiếu nháp chưa cộng tồn. Gửi phiếu để xác nhận theo quyền; phiếu có ngoại lệ cần chủ cửa hàng phê duyệt."]
        ];
        sections = [.. sections,
            ["GIAO BÙ TỪ YÊU CẦU TRẢ HÀNG", "Mẫu giao bù dùng cùng cột nhận hàng với mẫu kế hoạch và nhập đột xuất. Giữ nguyên mã định danh yêu cầu, mã yêu cầu và phiếu nhập gốc tại trang Thông tin đơn hàng. Nhà cung cấp chỉ điền hàng thực giao đợt này, giá, số lô mới, NSX, HSD và hàng lỗi. Tải lại tạo phiếu nhập mới tự liên kết; chỉ hàng đạt cập nhật tiến độ khi xác nhận, không cộng tồn hai lần."],
            ["KIỂM NHẬN CHẤT LƯỢNG THEO LÔ", "Ví dụ nhận 100 bao: lô A 60 bao, lỗi 2; lô B 40 bao, lỗi 3. Ghi hai dòng, H là 60/40, N là 2/3. Hệ thống nhập kho và tính tiền cho 58 + 37 = 95 bao đạt. 5 bao lỗi được ghi riêng, chờ xử lý. File cũ chưa có cột lỗi được hiểu là 0 lỗi."],
            ["NHẬN NHIỀU ĐỢT VÀ NHIỀU LÔ", "Có thể dùng lại file cũ hoặc tải Excel mới từ kế hoạch. Cập nhật mã chứng từ cho đợt mới và thay toàn bộ ô thực nhận bằng dữ liệu đợt này. Mỗi lô một dòng, chép mã và quy cách vào dòng trống khi tách lô. Để trống dòng chưa nhận. Không cộng các đợt trước vào số lượng đợt này. Ngày, giờ nhận hàng để trống; hệ thống tự sinh lúc tạo phiếu, không dùng ngày giờ để phân biệt các đợt."],
            ["CHỨNG TỪ VÀ PHÊ DUYỆT", "Mỗi đợt giao dùng một mã chứng từ khác nhau. Có thể dùng chung số hóa đơn cho nhiều đợt. Không dùng lại mã chứng từ dù thay số hóa đơn. Nếu không có mã chứng từ, xác nhận đây là đợt mới trên giao diện; nếu nội dung hàng trùng phiếu trước thì ghi rõ lý do. Vượt số lượng còn lại hoặc giá đặt sẽ cần chủ cửa hàng phê duyệt theo quy tắc hiện hành."],
            ["THÔNG TIN ĐẶT HÀNG", "Ô xám là tham khảo tại lúc xuất. Số lượng đã nhận và còn lại có thể thay đổi; hệ thống luôn đối chiếu kế hoạch trong database khi kiểm tra, gửi duyệt và xác nhận. Thành tiền thực nhận được tính lại từ số lượng và giá, không lấy tổng tiền trong Excel."]];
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
