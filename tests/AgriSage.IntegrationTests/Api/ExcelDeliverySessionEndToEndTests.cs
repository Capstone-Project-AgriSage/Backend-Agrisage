using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Application.Features.Inventory;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

public sealed class ExcelDeliverySessionEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact]
    public async Task Identical_workbook_receives_10_plus_10_boxes_once_per_session_and_rechecks_stale_drafts()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var owner = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Receiving staff", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        var supplier = Id(await OkAsync(await owner.PostAsJsonAsync("/api/suppliers", new { name = "Delivery supplier" }, token), token));
        Guid productId, boxId;
        using (var scope = fixture.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var category = await db.Products.Select(p => p.CategoryId).FirstAsync(token);
            var baseUnit = await db.Units.SingleAsync(u => u.Code == "BOTTLE", token);
            var boxUnit = new Unit("BOX", "Hộp");
            var product = new Product(category, "EXCEL-20", "Asusu 20WP");
            product.AddPackaging(baseUnit.Id, 1, true, false, true, "ACTIVE");
            boxId = product.AddPackaging(boxUnit.Id, 50, false, true, true, "ACTIVE", "Hộp").Id;
            var stocked = new StoreProduct(fixture.StoreId, product.Id);
            productId = stocked.Id;
            db.AddRange(boxUnit, product, stocked);
            await db.SaveChangesAsync(token);
        }
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        const string plans = "/api/inventory/purchase-plans";
        const string receipts = "/api/goods-receipts";
        var planId = Id(await OkAsync(await owner.PostAsJsonAsync(plans,
            new PurchasePlanInput(supplier, today, [new(productId, boxId, 20, 30000)], Commit: true), token), token));
        var planRoute = plans + "/" + planId;
        await OkAsync(await owner.PostAsJsonAsync(planRoute + "/order", new PurchasePlanSchedule(today), token), token);
        using var workbook = new XLWorkbook(new MemoryStream(await staff.GetByteArrayAsync(planRoute + "/order-excel", token)));
        var sheet = workbook.Worksheet("Nhập hàng");
        sheet.Cell("H6").Value = 10;
        sheet.Cell("I6").Value = 30000;
        sheet.Cell("J6").Value = "SAME-LOT";
        sheet.Cell("L6").Value = today.AddYears(1).ToDateTime(TimeOnly.MinValue);
        var header = workbook.Worksheet("Thông tin đơn hàng");
        header.Cell("B12").Value = "HD-MAU-001";
        header.Cell("B14").Value = "PGH-MAU-001";
        header.Cell("B10").Value = "08/12/2020"; header.Cell("B11").Value = "08:30";
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        var bytes = output.ToArray(); // Exactly the same bytes for every delivery and retry.
        var key1 = Guid.NewGuid();
        var key2 = Guid.NewGuid();
        var staleKey = Guid.NewGuid();
        using (var missing = await staff.PostAsync(receipts + "/import", Form(null), token))
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using (var empty = await staff.PostAsync(receipts + "/import", Form(Guid.Empty), token))
            Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        var firstPreview = await OkAsync(await staff.PostAsync(receipts + "/import/preview", Form(null), token), token);
        Assert.Empty(firstPreview.GetProperty("rows")[0].GetProperty("approvalReasons").EnumerateArray());
        // Concurrent double-click / transport replay creates one receipt and one operation marker.
        var repeated = await Task.WhenAll(Import(key1), Import(key1));
        var firstId = Id(repeated[0]);
        Assert.Equal(firstId, Id(repeated[1]));
        Assert.Equal(300000m, repeated[0].GetProperty("totalAmount").GetDecimal());
        await AssertProgress(0, "ORDERED", 1);
        Assert.Equal("CONFIRMED", (await Submit(firstId)).GetProperty("status").GetString());
        await Submit(firstId);
        await AssertProgress(500, "PARTIALLY_RECEIVED", 1);
        // The next-delivery download must use current progress and contain no previous actual delivery/document.
        using (var nextDelivery = new XLWorkbook(new MemoryStream(await staff.GetByteArrayAsync(planRoute + "/order-excel", token))))
        {
            Assert.Equal(new[] { "Thông tin đơn hàng", "Nhập hàng", "Sản phẩm", "Hướng dẫn" }, nextDelivery.Worksheets.Select(s => s.Name).ToArray());
            var nextLines = nextDelivery.Worksheet("Nhập hàng");
            Assert.Equal(20m, nextLines.Cell("D6").GetValue<decimal>());
            Assert.Equal(10m, nextLines.Cell("F6").GetValue<decimal>());
            Assert.Equal(10m, nextLines.Cell("G6").GetValue<decimal>());
            Assert.True(nextLines.Cell("H6").IsEmpty());
            Assert.True(nextDelivery.Worksheet("Thông tin đơn hàng").Cell("B14").IsEmpty());
        }
        // A changed file under the same key must conflict instead of making another receipt.
        sheet.Cell("H6").Value = 11;
        using var changed = new MemoryStream(); workbook.SaveAs(changed);
        using (var conflict = await staff.PostAsync(receipts + "/import", Form(key1, changed.ToArray()), token))
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var duplicatePreview = await OkAsync(await staff.PostAsync(receipts + "/import/preview", Form(null), token), token);
        var previous = duplicatePreview.GetProperty("duplicateDeliveryReceipt");
        Assert.Equal(firstId, Id(previous));
        Assert.Equal("CONFIRMED", previous.GetProperty("status").GetString());
        Assert.Equal(10, previous.GetProperty("lines")[0].GetProperty("acceptedQuantity").GetInt64());
        using (var duplicate = await staff.PostAsync(receipts + "/import", Form(Guid.NewGuid()), token))
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var secondId = Id(await Import(key2));
        var staleId = Id(await Import(staleKey)); // Prepared before another operator finishes the plan.
        Assert.NotEqual(firstId, secondId);
        Assert.Equal("HD-MAU-001", repeated[0].GetProperty("supplierInvoiceNumber").GetString());
        Assert.Equal(today, DateOnly.FromDateTime(repeated[0].GetProperty("receivedAt").GetDateTimeOffset().ToOffset(TimeSpan.FromHours(7)).DateTime));
        await AssertProgress(500, "PARTIALLY_RECEIVED", 3); // Drafts never count toward stock/progress.
        Assert.Equal("CONFIRMED", (await Submit(secondId)).GetProperty("status").GetString());
        await Submit(secondId);
        Assert.Equal(firstId, Id(await Import(key1))); // Retry remains valid on a completed plan.
        Assert.Equal(secondId, Id(await Import(key2)));
        await AssertProgress(1000, "COMPLETED", 3);
        // Submission rechecks current remaining stock even though the draft was created earlier.
        Assert.Equal("PENDING_APPROVAL", (await Submit(staleId)).GetProperty("status").GetString());
        using (var forbidden = await staff.PostAsync(receipts + "/" + staleId + "/confirm", null, token))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        await AssertProgress(1000, "COMPLETED", 3);
        await OkAsync(await owner.PostAsJsonAsync(receipts + "/" + staleId + "/reject", new { reason = "No extra delivery" }, token), token);
        await OkAsync(await staff.PostAsJsonAsync(receipts + "/" + staleId + "/cancel", new { reason = "No extra delivery" }, token), token);
        Assert.Equal("CANCELLED", (await Import(staleKey)).GetProperty("status").GetString());
        using (var closed = await staff.PostAsync(receipts + "/import", Form(Guid.NewGuid()), token))
            Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
        using var verify = fixture.Scope();
        var context = verify.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(3, await context.InventoryWriteOperations.CountAsync(o => o.Operation == "GOODS_RECEIPT_IMPORT", token));
        Assert.Equal(2, await context.StockMovements.CountAsync(m => m.GoodsReceiptId == firstId || m.GoodsReceiptId == secondId, token));
        Assert.Equal(1000, await context.StockMovementItems.Where(i => context.StockMovements.Any(m => m.Id == i.StockMovementId && (m.GoodsReceiptId == firstId || m.GoodsReceiptId == secondId)))
            .SumAsync(i => i.QuantityDeltaBase, token));
        Assert.False(await context.StockMovements.AnyAsync(m => m.GoodsReceiptId == staleId, token));
        Assert.Equal(1000, await context.InventoryLots.Where(l => l.StoreProductId == productId).SumAsync(l => l.Balance.QuantityOnHand, token));

        MultipartFormDataContent Form(Guid? key, byte[]? data = null)
        {
            var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(data ?? bytes), "file", "Same-10-boxes.xlsx");
            if (key.HasValue) form.Add(new StringContent(key.Value.ToString()), "idempotencyKey");
            if (key == key2 || key == staleKey)
            {
                form.Add(new StringContent("true"), "overrideDeliveryReference");
                form.Add(new StringContent(key == key2 ? "PGH-MAU-002" : "PGH-MAU-003"), "supplierDeliveryReference");
            }
            return form;
        }
        async Task<JsonElement> Import(Guid key) => await OkAsync(await staff.PostAsync(receipts + "/import", Form(key), token), token);
        async Task<JsonElement> Submit(Guid id) => await OkAsync(await staff.PostAsync(receipts + "/" + id + "/submit", null, token), token);
        async Task AssertProgress(long quantity, string status, int count)
        {
            var view = await OkAsync(await staff.GetAsync(planRoute, token), token);
            Assert.Equal(status, view.GetProperty("status").GetString());
            Assert.Equal(quantity, view.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
            Assert.Equal(1000 - quantity, view.GetProperty("lines")[0].GetProperty("remainingBaseQuantity").GetInt64());
            Assert.Equal(quantity / 10m, view.GetProperty("progressPercent").GetDecimal());
            Assert.Equal(count, view.GetProperty("receipts").GetArrayLength());
            Assert.All(view.GetProperty("receipts").EnumerateArray(), receipt => Assert.True(receipt.GetProperty("id").GetGuid() != Guid.Empty));
        }
    }
    [CreditDbFact]
    public async Task Undocumented_deliveries_require_confirmation_and_audited_reason_for_matching_rows_and_may_share_time_invoice_and_lots()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        var at = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await using var host = Start(factory, fixture, services => services.AddSingleton<AgriSage.Application.Common.Interfaces.IDateTimeProvider>(new FixedClock(at)));
        using var owner = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "No document receiving staff", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        var supplier = Id(await OkAsync(await owner.PostAsJsonAsync("/api/suppliers", new { name = "No document supplier" }, token), token));
        var expiry = DateOnly.FromDateTime(at.UtcDateTime).AddYears(1);
        var bytes = Rows(["SKU", "Bottle", 5, 100, "LOT-A", expiry], ["SKU", "Bottle", 5, 200, "LOT-B", expiry]);
        var reordered = Rows(["SKU", "Bottle", 5, 200.00m, " lot-b ", expiry], ["SKU", "Bottle", 5, 100.00m, "lot-a", expiry]);
        const string root = "/api/goods-receipts";
        var firstKey = Guid.NewGuid(); var secondKey = Guid.NewGuid();
        using (var refused = await staff.PostAsync(root + "/import", Form(firstKey, false), token))
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var first = await OkAsync(await staff.PostAsync(root + "/import", Form(firstKey, true), token), token);
        Assert.Equal(at, first.GetProperty("receivedAt").GetDateTimeOffset());
        await Confirm(Id(first));
        var preview = await OkAsync(await staff.PostAsync(root + "/import/preview", Form(secondKey, false, data: reordered), token), token);
        Assert.Equal(Id(first), Id(preview.GetProperty("similarContentReceipt")));
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("duplicateDeliveryReceipt").ValueKind);
        using (var noConfirmation = await staff.PostAsync(root + "/import", Form(secondKey, false, data: reordered), token))
            Assert.Equal(HttpStatusCode.BadRequest, noConfirmation.StatusCode);
        using (var noReason = await staff.PostAsync(root + "/import", Form(secondKey, true, "  ", reordered), token))
            Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        const string reason = "Nhà cung cấp giao thêm đợt mới, đã kiểm đếm thực tế";
        var second = await OkAsync(await staff.PostAsync(root + "/import", Form(secondKey, true, reason, reordered), token), token);
        Assert.NotEqual(Id(first), Id(second));
        Assert.Equal(at, second.GetProperty("receivedAt").GetDateTimeOffset()); // Exact same day, hour and second is allowed.
        Assert.Equal("HD-SHARED", second.GetProperty("supplierInvoiceNumber").GetString());
        await Confirm(Id(second));
        Assert.Equal(Id(second), Id(await OkAsync(await staff.PostAsync(root + "/import", Form(secondKey, true, reason, reordered), token), token)));
        // A delivery reference is usable before the invoice is available.
        var documented = await OkAsync(await staff.PostAsync(root + "/import", Form(Guid.NewGuid(), false, document: "PGH-WITHOUT-INVOICE"), token), token);
        Assert.Equal(JsonValueKind.Null, documented.GetProperty("supplierInvoiceNumber").ValueKind);
        using (var duplicate = await staff.PostAsync(root + "/import", Form(Guid.NewGuid(), false, document: " pgh-without-invoice "), token))
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var scope = fixture.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var secondId = Id(second);
        Assert.Equal(reason, await db.AuditLogs.Where(log => log.Action == "GOODS_RECEIPT_EXCEL_DELIVERY" && log.EntityId == secondId).Select(log => log.Reason).SingleAsync(token));
        Assert.Equal(1020, await db.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));
        Assert.Equal(2, await db.StockMovements.CountAsync(m => m.GoodsReceiptId != null, token));

        MultipartFormDataContent Form(Guid key, bool confirm, string? explanation = null, byte[]? data = null, string? document = null)
        {
            var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(data ?? bytes), "file", "Legacy-reused.xlsx");
            form.Add(new StringContent(supplier.ToString()), "supplierId");
            form.Add(new StringContent(key.ToString()), "idempotencyKey");
            form.Add(new StringContent(confirm.ToString()), "confirmNewDelivery");
            form.Add(new StringContent("2030-01-01T23:59:00+07:00"), "receivedAt"); // Ignored even for a legacy file.
            if (document is null) form.Add(new StringContent("HD-SHARED"), "supplierInvoiceNumber");
            else form.Add(new StringContent(document), "supplierDeliveryReference");
            if (explanation is not null) form.Add(new StringContent(explanation), "newDeliveryReason");
            return form;
        }
        async Task Confirm(Guid id)
        {
            Assert.Equal("PENDING_APPROVAL", (await OkAsync(await staff.PostAsync(root + "/" + id + "/submit", null, token), token)).GetProperty("status").GetString());
            await OkAsync(await owner.PostAsync(root + "/" + id + "/confirm", null, token), token);
        }
    }

    private sealed class FixedClock(DateTimeOffset at) : AgriSage.Application.Common.Interfaces.IDateTimeProvider
    {
        public DateTimeOffset UtcNow => at;
    }

    private static byte[] Rows(params object?[][] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Receipt");
        var columns = AgriSage.Application.Features.GoodsReceipts.Import.ReceiptSheetColumns.All;
        for (var col = 0; col < columns.Count; col++) sheet.Cell(1, col + 1).Value = columns[col];
        for (var row = 0; row < rows.Length; row++)
            for (var col = 0; col < rows[row].Length; col++)
                sheet.Cell(row + 2, col + 1).Value = rows[row][col] is DateOnly date ? date.ToDateTime(TimeOnly.MinValue) : XLCellValue.FromObject(rows[row][col]);
        using var buffer = new MemoryStream(); workbook.SaveAs(buffer); return buffer.ToArray();
    }

    private static Guid Id(JsonElement response) => response.GetProperty("id").GetGuid();
}
