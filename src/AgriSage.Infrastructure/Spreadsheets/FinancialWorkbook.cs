using AgriSage.Application.Features.Reports;
using ClosedXML.Excel;

namespace AgriSage.Infrastructure.Spreadsheets;

public sealed class FinancialWorkbook : IFinancialWorkbook
{
    public byte[] Export(FinancialStatement report, bool revenue)
    {
        using var book = new XLWorkbook();
        var period = $"{report.FromDate:dd/MM/yyyy} – {report.ToDate:dd/MM/yyyy}";
        var now = $"Tại ngày {report.SnapshotDate:dd/MM/yyyy}";
        void Sheet(string name, string scope, string[] headers, IEnumerable<object[]> rows)
        {
            var sheet = book.AddWorksheet(name);
            var title = sheet.Range(1, 1, 1, headers.Length).Merge();
            title.FirstCell().Value = $"{name}   ·   {scope}   ·   VND";
            title.Style.Font.Bold = true;
            title.Style.Font.FontSize = 13;
            sheet.Row(1).Height = 26;
            var header = sheet.Range(2, 1, 2, headers.Length);
            header.Style.Fill.BackgroundColor = XLColor.FromHtml("#135849");
            header.Style.Font.FontColor = XLColor.White;
            header.Style.Font.Bold = true;
            for (int i = 0; i < headers.Length; i++)
            {
                sheet.Cell(2, i + 1).Value = headers[i];
                sheet.Column(i + 1).Width = i == 0 ? 38 : Math.Max(20, headers[i].Length + 5);
            }
            int n = 2;
            foreach (var row in rows)
            {
                n++;
                for (int i = 0; i < row.Length; i++)
                {
                    var cell = sheet.Cell(n, i + 1);
                    if (row[i] is decimal amount)
                    {
                        cell.Value = amount;
                        cell.Style.NumberFormat.Format = "#,##0;[Red](#,##0);0";
                    }
                    else cell.Value = row[i].ToString();
                }
                if (n % 2 == 0) sheet.Range(n, 1, n, headers.Length).Style.Fill.BackgroundColor = XLColor.FromHtml("#EBF5F0");
            }
            sheet.SheetView.Freeze(2, 1);
        }

        if (revenue)
        {
            var s = report.Sales.Totals;
            var cash = report.Cash.Totals;
            Sheet("Doanh thu", period, ["Chỉ tiêu", "Số tiền"], [
                ["Bán trước giảm giá", report.BeforeDiscount], ["Giảm giá đã trừ", s.Discount],
                ["Giá trị giao", s.FulfilledValue], ["Hàng trả", s.ReturnValue], ["Doanh thu thuần", s.NetSales],
                ["Giá vốn xuất bán", s.CostOfGoods], ["Lợi nhuận gộp trước trả", s.GrossProfit],
                ["Tiền thực thu", cash.ReceivedAmount], ["Tiền hoàn", cash.RefundedAmount], ["Thu ròng", cash.NetReceivedAmount],
                ["Trong thực thu • thu nợ gốc", report.Total.PaidPrincipal],
                ["Trong thực thu • thu lãi", report.Total.PaidInterest]]);
            Sheet("Bán hàng theo ngày", period, ["Ngày", "Giá trị giao", "Giảm giá đã trừ", "Trả lại", "Thuần", "Giá vốn", "Lãi gộp trước trả"],
                report.Sales.Rows.Select(x => new object[] { x.Key, x.FulfilledValue, x.Discount, x.ReturnValue, x.NetSales, x.CostOfGoods, x.GrossProfit }));
        }
        else
        {
            Sheet("Công nợ", period, ["Khách hàng", "Gốc đầu", "Phát sinh gốc", "Thu gốc", "Giảm do trả", "Điều chỉnh khác",
                "Gốc cuối", "Lãi đầu", "Lãi trong hạn", "Lãi quá hạn", "Thu lãi", "Giảm lãi", "Lãi cuối", "Dư cuối"],
                report.Customers.Append(report.Total).Select(x => new object[] { x.Customer, x.Opening, x.Issued, x.PaidPrincipal,
                    x.Returned, x.Adjustments, x.Closing, x.OpeningInterest, x.Regular, x.Late, x.PaidInterest, x.Waived, x.ClosingInterest, x.Outstanding }));
            Sheet("Hạn mức và dự báo", now, ["Khách hàng", "Hạn mức", "Đã sử dụng", "Trong đó đang giữ", "Còn lại", "Lãi dự kiến ngoài sổ", "Gốc còn lại"],
                report.Positions.Select(x => new object[] { x.Customer, x.Limit, x.Used, x.Held, x.Available, x.Projected, x.Principal }));
            Sheet("Vụ thu nợ", now, ["Vụ", "Dư nợ"], report.Seasons.Select(x => new object[] { x.Season, x.Outstanding }));
            Sheet("Tuổi nợ", now, ["Khách hàng", "Chưa quá hạn", "1–30 ngày", "31–60 ngày", "61–90 ngày", "Trên 90 ngày", "Tổng quá hạn", "Dư nợ"],
                report.Aging.Rows.Select(x => new object[] { x.FullName, x.NotDue, x.Days1To30, x.Days31To60, x.Days61To90, x.Over90, x.Total - x.NotDue, x.Total }));
            Sheet("Thu hồi nợ", period, ["Phiếu thu", "Ngày thu", "Khách hàng", "Nhóm khi thu", "Phương thức", "Người xác nhận", "Đã thu"],
                report.Receipts.Select(r => new object[] { r.PaymentNumber, r.Day.ToString("dd/MM/yyyy"), r.FullName,
                    r.CustomerGroup?.Name ?? "Chưa phân nhóm", r.Method, r.StaffName, r.Amount }));
            Sheet("Nhóm khách hàng", now, ["Nhóm", "Tổng khách", "Đang nợ", "Dư nợ", "Quá hạn", "Tỷ lệ quá hạn", "Hạn mức"],
                report.Groups.Select(g => new object[] { g.CustomerGroup?.Name ?? "Chưa phân nhóm", g.Members.Count, g.CustomersWithDebt,
                    g.Outstanding, g.OverdueAmount, g.Outstanding > 0 ? (g.OverdueAmount / g.Outstanding).ToString("P1") : "—", g.TotalCreditLimit }));
        }
        using var output = new MemoryStream();
        book.SaveAs(output);
        return output.ToArray();
    }
}
