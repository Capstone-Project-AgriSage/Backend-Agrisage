using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Application.Features.GoodsReceipts.Import;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Spreadsheets;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

// WF-04 end to end (BM04 TC-WF04-10): an Excel receipt with an expired row saves nothing; the correct sheet is previewed,
// imported as a DRAFT by sale staff and approved by the owner, creating the lot (product + lot number + expiry) with STOCK_IN at the
// purchase cost; a stocktake starts right after the receipt (no waiting, design §35.24); a counter sale from the new lot
// during the count makes only that line stale, it is refreshed at once and counted 2 bottles short; sale staff cannot
// complete it, the owner does and the difference is posted; the lot's stock card balances (opening + in − out = closing
// = 97). Every call goes through HTTP.
public sealed class ReceiptToStocktakeEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact]
    public async Task An_excel_receipt_creates_a_lot_and_a_stocktake_difference_is_posted_and_balanced()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Sale Staff", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var supplier = await OkAsync(await owner.PostAsJsonAsync("/api/suppliers", new { name = "Đại lý cấp 1 (E2E)", code = "NCC-E2E" }, token), token);
        var supplierId = supplier.GetProperty("id").GetGuid();

        // A sheet with an expired row is refused as a whole and names the row; nothing is saved.
        var refused = await staff.PostAsync("/api/goods-receipts/import",
            Form(supplierId, Xlsx(["SKU", "Bottle", 10, 80_000, "LOT-OLD", today.AddDays(-1)])), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        using (var s = e.Scope())
            Assert.False(await s.ServiceProvider.GetRequiredService<AgriSageDbContext>().GoodsReceipts.AnyAsync(token));

        // The correct sheet stays editable until staff submit it for the owner's decision.
        var sheet = Xlsx(["SKU", "Bottle", 100, 80_000, "LOT-E2E", new DateOnly(2028, 6, 30)]);
        await OkAsync(await staff.PostAsync("/api/goods-receipts/import/preview", Form(supplierId, sheet), token), token);
        var draft = await OkAsync(await staff.PostAsync("/api/goods-receipts/import", Form(supplierId, sheet), token), token);
        Assert.Equal("DRAFT", draft.GetProperty("status").GetString());
        var receiptId = draft.GetProperty("id").GetGuid();
        var receiptUrl = $"/api/goods-receipts/{receiptId}";
        var confirmUrl = receiptUrl + "/confirm";
        var itemId = draft.GetProperty("items")[0].GetProperty("id").GetGuid();
        var itemUrl = $"{receiptUrl}/items/{itemId}";
        var revisedLine = new { receivedQuantity = 100, purchaseUnitCost = 81_000, supplierLotNumber = "LOT-E2E", expiryDate = new DateOnly(2028, 6, 30) };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsync(confirmUrl, null, token)).StatusCode);
        var pending = await OkAsync(await staff.PostAsync(receiptUrl + "/submit", null, token), token);
        Assert.Equal("PENDING_APPROVAL", pending.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsync(confirmUrl, null, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync(receiptUrl + "/reject", new { reason = "Cannot reject" }, token)).StatusCode);
        Assert.False((await staff.PutAsJsonAsync(itemUrl, revisedLine, token)).IsSuccessStatusCode);

        var rejected = await OkAsync(await owner.PostAsJsonAsync(receiptUrl + "/reject", new { reason = "Kiểm tra lại đơn giá" }, token), token);
        Assert.Equal("REJECTED", rejected.GetProperty("status").GetString());
        var staffView = await OkAsync(await staff.GetAsync(receiptUrl, token), token);
        Assert.Equal("Kiểm tra lại đơn giá", staffView.GetProperty("rejectionReason").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsync(confirmUrl, null, token)).StatusCode);
        using (var s = e.Scope())
        {
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            Assert.False(await db.InventoryLots.AnyAsync(lot => lot.LotNumber == "LOT-E2E", token));
            Assert.False(await db.StockMovements.AnyAsync(movement => movement.GoodsReceiptId == receiptId, token));
        }

        await OkAsync(await staff.PutAsJsonAsync(itemUrl, revisedLine, token), token);
        var resubmitted = await OkAsync(await staff.PostAsync(receiptUrl + "/submit", null, token), token);
        Assert.Equal("PENDING_APPROVAL", resubmitted.GetProperty("status").GetString());
        var confirmed = await OkAsync(await owner.PostAsync(confirmUrl, null, token), token);
        Assert.Equal("CONFIRMED", confirmed.GetProperty("status").GetString());
        Assert.Equal(81_000m, confirmed.GetProperty("items")[0].GetProperty("purchaseUnitCost").GetDecimal());
        Assert.Equal(e.User.UserId!.Value, confirmed.GetProperty("confirmedBy").GetGuid());
        Assert.Equal(receiptId, (await OkAsync(await owner.PostAsync(confirmUrl, null, token), token)).GetProperty("id").GetGuid());
        var lotId = confirmed.GetProperty("items")[0].GetProperty("inventoryLotId").GetGuid();
        Assert.NotEqual(e.LotId, lotId);

        // Stocktake right after the receipt: the receipt is in the snapshot, so nothing waits (design §35.24).
        var stocktake = await OkAsync(await staff.PostAsJsonAsync("/api/stocktakes",
            new { storeProductIds = new[] { e.StoreProductId } }, token), token);
        var stocktakeId = stocktake.GetProperty("id").GetGuid();
        var started = await OkAsync(await staff.PostAsync($"/api/stocktakes/{stocktakeId}/start", null, token), token);
        Assert.Equal("IN_PROGRESS", started.GetProperty("status").GetString());
        var newLotLine = started.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("inventoryLotId").GetGuid() == lotId);
        Assert.Equal(100, newLotLine.GetProperty("systemQuantitySnapshot").GetInt64());

        // While the shelves are counted a walk-in buys 1 bottle of the new lot at the counter: 99 left, 2 of them damaged.
        await OkAsync(await staff.PostAsJsonAsync("/api/counter-sales", new
        {
            customerType = "WALK_IN",
            items = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 1L, lots = new[] { new { inventoryLotId = lotId, baseQuantity = 1L } } } },
        }, token), token);
        var counts = started.GetProperty("items").EnumerateArray().Select(i =>
        {
            var system = i.GetProperty("systemQuantitySnapshot").GetInt64();
            return i.GetProperty("inventoryLotId").GetGuid() == lotId
                ? (object)new { itemId = i.GetProperty("id").GetGuid(), countedQuantity = 97L, reasonCode = "DAMAGED" }
                : new { itemId = i.GetProperty("id").GetGuid(), countedQuantity = system, reasonCode = (string?)null };
        }).ToArray();
        Assert.Equal(2, counts.Length);
        var counted = await OkAsync(await staff.PutAsJsonAsync($"/api/stocktakes/{stocktakeId}/counts", new { counts }, token), token);

        // Only the new lot moved between its snapshot and its count: completing is refused for that line alone.
        Assert.All(counted.GetProperty("items").EnumerateArray(), i => Assert.Equal(
            i.GetProperty("inventoryLotId").GetGuid() == lotId, i.GetProperty("isStale").GetBoolean()));
        var stale = await staff.PostAsync($"/api/stocktakes/{stocktakeId}/submit", null, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stale.StatusCode);
        Assert.Contains(lotId.ToString(), await stale.Content.ReadAsStringAsync(token));

        // Refreshed at once (no waiting): the new snapshot has 99, the line is counted again (97, damaged).
        var refreshed = await OkAsync(await staff.PostAsync($"/api/stocktakes/{stocktakeId}/refresh-stale", null, token), token);
        var line = refreshed.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("inventoryLotId").GetGuid() == lotId);
        Assert.Equal(99, line.GetProperty("systemQuantitySnapshot").GetInt64());
        Assert.False(line.GetProperty("isStale").GetBoolean());
        await OkAsync(await staff.PutAsJsonAsync($"/api/stocktakes/{stocktakeId}/counts", new
        {
            counts = new[] { new { itemId = line.GetProperty("id").GetGuid(), countedQuantity = 97L, reasonCode = "DAMAGED" } },
        }, token), token);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsync($"/api/stocktakes/{stocktakeId}/complete", null, token)).StatusCode);
        await OkAsync(await staff.PostAsync($"/api/stocktakes/{stocktakeId}/submit", null, token), token);
        var completed = await OkAsync(await owner.PostAsync($"/api/stocktakes/{stocktakeId}/complete", null, token), token);
        Assert.Equal("APPROVED", completed.GetProperty("status").GetString());

        // The lot's stock card balances: 0 + 100 in − 1 sold − 2 damaged = 97.
        var card = await OkAsync(await owner.GetAsync(
            $"/api/inventory/stock-card?storeProductId={e.StoreProductId}&inventoryLotId={lotId}&fromDate={today:yyyy-MM-dd}&toDate={today:yyyy-MM-dd}", token), token);
        var lines = card.GetProperty("lines").EnumerateArray().ToList();
        var inQty = lines.Sum(l => l.GetProperty("inBaseQuantity").GetInt64());
        var outQty = lines.Sum(l => l.GetProperty("outBaseQuantity").GetInt64());
        Assert.Equal(100, inQty);
        Assert.Equal(3, outQty);
        Assert.Equal(card.GetProperty("openingBaseQuantity").GetInt64() + inQty - outQty, card.GetProperty("closingBaseQuantity").GetInt64());
        Assert.Equal(97, card.GetProperty("closingBaseQuantity").GetInt64());
        using var export = await staff.GetAsync(
            $"/api/inventory/stock-card/export?storeProductId={e.StoreProductId}&inventoryLotId={lotId}&fromDate={today:yyyy-MM-dd}&toDate={today:yyyy-MM-dd}", token);
        export.EnsureSuccessStatusCode();
        using var exported = new XLWorkbook(await export.Content.ReadAsStreamAsync(token));
        var ledger = exported.Worksheet("Thẻ kho");
        var total = ledger.LastRowUsed()!;
        Assert.Equal(100, total.Cell(6).GetValue<long>());
        Assert.Equal(3, total.Cell(7).GetValue<long>());
        Assert.Equal(97, total.Cell(8).GetValue<long>());
        using (var s = e.Scope())
            Assert.Equal(97, (await s.ServiceProvider.GetRequiredService<AgriSageDbContext>().InventoryLotBalances.AsNoTracking()
                .SingleAsync(b => b.InventoryLotId == lotId, token)).QuantityOnHand);
    }

    // A filled receipt sheet in template order (SKU, Packaging, Quantity, UnitCost, LotNumber, ExpiryDate, ManufactureDate).
    internal static byte[] Xlsx(params object?[] row)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet(ClosedXmlReceiptSpreadsheet.ReceiptSheet);
        for (var column = 0; column < ReceiptSheetColumns.All.Count; column++)
            sheet.Cell(1, column + 1).Value = ReceiptSheetColumns.All[column];
        for (var column = 0; column < row.Length; column++)
            sheet.Cell(2, column + 1).Value = row[column] is DateOnly d ? d.ToDateTime(TimeOnly.MinValue) : XLCellValue.FromObject(row[column]);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    internal static MultipartFormDataContent Form(Guid supplierId, byte[] sheet)
    {
        var form = new MultipartFormDataContent { { new StringContent(supplierId.ToString()), "supplierId" } };
        form.Add(new StringContent(Guid.NewGuid().ToString()), "idempotencyKey");
        form.Add(new StringContent("true"), "confirmNewDelivery");
        form.Add(new StringContent("Confirmed separate test delivery"), "newDeliveryReason");
        var file = new ByteArrayContent(sheet);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        form.Add(file, "file", "nhap-kho.xlsx");
        return form;
    }
}
