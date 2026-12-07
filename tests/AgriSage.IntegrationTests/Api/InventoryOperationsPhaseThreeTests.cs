using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Application.Features.GoodsReceipts;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Stocktakes;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

public sealed class InventoryOperationsPhaseThreeTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [Fact]
    public void Old_request_hash_payload_remains_unchanged_for_legacy_retries()
    {
        var key = Guid.NewGuid();
        var receiptId = Guid.NewGuid();
        var lines = new[] { new SupplierReturnLine(Guid.NewGuid(), 2) };
        var oldIdentity = new { ReceiptId = receiptId, Request = new { Reason = "Legacy", OperationKey = key, Lines = lines } };
        var newIdentity = new { ReceiptId = receiptId, Request = new GoodsReceiptCorrectionRequest("Legacy", key, lines) };
        Assert.Equal(JsonSerializer.Serialize(oldIdentity), JsonSerializer.Serialize(newIdentity));
    }

    [CreditDbFact]
    public async Task Refund_closes_supplier_obligation_but_replacement_reopens_only_its_quantity()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var client = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        var supplier = Id(await OkAsync(await client.PostAsJsonAsync("/api/suppliers", new { name = "Resolution supplier", code = "QA-RESOLUTION" }, token), token));
        var plan = Id(await OkAsync(await client.PostAsJsonAsync("/api/inventory/purchase-plans",
            new PurchasePlanInput(supplier, today, [new(fixture.StoreProductId, fixture.PackagingId, 20)]), token), token));
        var planPath = $"/api/inventory/purchase-plans/{plan}";
        await OkAsync(await client.PostAsync(planPath + "/commit", null, token), token);
        await OkAsync(await client.PostAsJsonAsync(planPath + "/order", new PurchasePlanSchedule(today), token), token);
        var draft = await OkAsync(await client.PostAsJsonAsync("/api/goods-receipts",
            new CreateGoodsReceiptRequest(supplier, SupplierInvoiceNumber: "QA-RESOLUTION", PurchasePlanId: plan,
                SupplierDeliveryReference: "01", OperationKey: Guid.NewGuid(),
                Items: [new(fixture.StoreProductId, fixture.PackagingId, 20, 200, "QA-LOT", today, today.AddMonths(2))]), token), token);
        var receiptId = Id(draft);
        await OkAsync(await client.PostAsync($"/api/goods-receipts/{receiptId}/submit", null, token), token);
        var receipt = await OkAsync(await client.PostAsync($"/api/goods-receipts/{receiptId}/confirm", null, token), token);
        var itemId = Id(receipt.GetProperty("items")[0]);
        var path = $"/api/goods-receipts/{receiptId}/supplier-returns";
        var refund = new GoodsReceiptCorrectionRequest("Refund", Guid.NewGuid(), [new(itemId, 3)], "REFUND");
        var responses = await Task.WhenAll(client.PostAsJsonAsync(path, refund, token), client.PostAsJsonAsync(path, refund, token));
        Assert.Equal(Id(await OkAsync(responses[0], token)), Id(await OkAsync(responses[1], token)));
        using var differentResolution = await client.PostAsJsonAsync(path, refund with { Resolution = "REPLACEMENT" }, token);
        Assert.Equal(HttpStatusCode.Conflict, differentResolution.StatusCode);
        var afterRefund = await OkAsync(await client.GetAsync(planPath, token), token);
        Assert.Equal("COMPLETED", afterRefund.GetProperty("status").GetString());
        Assert.Equal(20, afterRefund.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
        var replacement = new GoodsReceiptCorrectionRequest("Replace", Guid.NewGuid(), [new(itemId, 2)], "REPLACEMENT");
        await OkAsync(await client.PostAsJsonAsync(path, replacement, token), token);
        var afterReplacement = await OkAsync(await client.GetAsync(planPath, token), token);
        Assert.Equal("PARTIALLY_RECEIVED", afterReplacement.GetProperty("status").GetString());
        Assert.Equal(18, afterReplacement.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
        var view = await OkAsync(await client.GetAsync($"/api/goods-receipts/{receiptId}", token), token);
        Assert.Equal(20, view.GetProperty("items")[0].GetProperty("baseQuantity").GetInt64());
        Assert.Equal(5, view.GetProperty("items")[0].GetProperty("returnedBaseQuantity").GetInt64());
        Assert.Contains(view.GetProperty("corrections").EnumerateArray(), c => c.GetProperty("reasonCode").GetString() == "SUPPLIER_RETURN_REFUND");
        Assert.Contains(view.GetProperty("corrections").EnumerateArray(), c => c.GetProperty("reasonCode").GetString() == "SUPPLIER_RETURN_REPLACEMENT");
        using var missingResolution = await client.PostAsJsonAsync(path, new GoodsReceiptCorrectionRequest("Missing", Guid.NewGuid(), [new(itemId, 1)]), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingResolution.StatusCode);
        using var scope = fixture.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(1015, await db.InventoryLotBalances.SumAsync(b => b.QuantityOnHand, token));
    }

    [CreditDbFact]
    public async Task Reversing_a_receipt_reopens_its_plan_and_supplier_return_keeps_a_cancelled_plan_closed()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var client = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        var supplier = Id(await OkAsync(await client.PostAsJsonAsync("/api/suppliers", new { name = "QA supplier", code = "QA-CORRECT" }, token), token));
        var planId = Id(await OkAsync(await client.PostAsJsonAsync("/api/inventory/purchase-plans",
            new PurchasePlanInput(supplier, today, [new(fixture.StoreProductId, fixture.PackagingId, 20)]), token), token));
        var planPath = $"/api/inventory/purchase-plans/{planId}";
        await OkAsync(await client.PostAsync(planPath + "/commit", null, token), token);
        await OkAsync(await client.PostAsJsonAsync(planPath + "/order", new PurchasePlanSchedule(today), token), token);

        var original = await Receive(20);
        var reversePath = $"/api/goods-receipts/{Id(original)}/reverse";
        var reverse = new GoodsReceiptCorrectionRequest("Receipt entered in error", Guid.NewGuid());
        var reversals = await Task.WhenAll(client.PostAsJsonAsync(reversePath, reverse, token),
            client.PostAsJsonAsync(reversePath, reverse, token));
        var reversal = await OkAsync(reversals[0], token);
        Assert.Equal(Id(reversal), Id(await OkAsync(reversals[1], token)));
        Assert.Equal(-20, reversal.GetProperty("items")[0].GetProperty("quantityDeltaBase").GetInt64());
        var reopened = await OkAsync(await client.GetAsync(planPath, token), token);
        Assert.Equal("ORDERED", reopened.GetProperty("status").GetString());
        Assert.Equal(0, reopened.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());

        var replacement = await Receive(12);
        await OkAsync(await client.PostAsJsonAsync(planPath + "/cancel", new PurchasePlanDecision("Nhà cung cấp ngừng giao hàng"), token), token);
        await OkAsync(await client.PostAsJsonAsync(planPath + "/cancel", new PurchasePlanDecision("Nhà cung cấp ngừng giao hàng"), token), token);
        var lineId = Id(replacement.GetProperty("items")[0]);
        var returnPath = $"/api/goods-receipts/{Id(replacement)}/supplier-returns";
        var returned = new GoodsReceiptCorrectionRequest("Damaged delivery", Guid.NewGuid(), [new(lineId, 4)], "REPLACEMENT");
        var movement = await OkAsync(await client.PostAsJsonAsync(returnPath, returned, token), token);
        Assert.Equal(Id(movement), Id(await OkAsync(await client.PostAsJsonAsync(returnPath, returned, token), token)));
        using var conflict = await client.PostAsJsonAsync(returnPath, returned with { Lines = [new(lineId, 5)] }, token);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var excess = await client.PostAsJsonAsync(returnPath,
            returned with { OperationKey = Guid.NewGuid(), Lines = [new(lineId, 9)] }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, excess.StatusCode);
        var cancelled = await OkAsync(await client.GetAsync(planPath, token), token);
        Assert.Equal("CANCELLED", cancelled.GetProperty("status").GetString());
        Assert.Equal(8, cancelled.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
        using var scope = fixture.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(1008, await db.InventoryLotBalances.SumAsync(b => b.QuantityOnHand, token));
        var moves = await db.StockMovements.Select(m => m.MovementNumber).ToListAsync(token);
        Assert.Equal(4, moves.Count);
        Assert.Equal(moves.Count, moves.Distinct().Count());

        async Task<JsonElement> Receive(int quantity)
        {
            var draft = await OkAsync(await client.PostAsJsonAsync("/api/goods-receipts",
                new CreateGoodsReceiptRequest(supplier, SupplierInvoiceNumber: "QA-INVOICE", PurchasePlanId: planId,
                    Items: [new(fixture.StoreProductId, fixture.PackagingId, quantity, 200, "QA-LOT", today, today.AddMonths(2))]), token), token);
            await OkAsync(await client.PostAsync($"/api/goods-receipts/{Id(draft)}/submit", null, token), token);
            return await OkAsync(await client.PostAsync($"/api/goods-receipts/{Id(draft)}/confirm", null, token), token);
        }
    }

    [CreditDbFact]
    public async Task A_new_discovered_lot_is_quarantined_and_has_no_stock_until_approval()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var client = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var draft = await OkAsync(await client.PostAsJsonAsync("/api/stocktakes",
            new CreateStocktakeRequest([fixture.StoreProductId]), token), token);
        var route = $"/api/stocktakes/{Id(draft)}";
        await OkAsync(await client.PostAsync(route + "/start", null, token), token);
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        var current = await OkAsync(await client.PostAsJsonAsync(route + "/items", new AddStocktakeLotRequest(
            DiscoveredLot: new(fixture.StoreProductId, "QA-DISCOVERED", today, today.AddMonths(1))), token), token);
        var found = current.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("lotNumber").GetString() == "QA-DISCOVERED");
        var lotId = found.GetProperty("inventoryLotId").GetGuid();
        var before = await OkAsync(await client.GetAsync($"/api/inventory/lots/{lotId}", token), token);
        Assert.Equal("QUARANTINED", before.GetProperty("status").GetString());
        Assert.Equal(0, before.GetProperty("quantityOnHand").GetInt64());
        var counts = current.GetProperty("items").EnumerateArray().Select(i => Id(i) == Id(found)
            ? new StocktakeCountRequest(Id(i), 3, 100, "OTHER", "Found on shelf")
            : new StocktakeCountRequest(Id(i), i.GetProperty("systemQuantitySnapshot").GetInt64())).ToArray();
        await OkAsync(await client.PutAsJsonAsync(route + "/counts", new StocktakeCountsRequest(counts), token), token);
        await OkAsync(await client.PostAsync(route + "/submit", null, token), token);
        await OkAsync(await client.PostAsync(route + "/complete", null, token), token);
        var after = await OkAsync(await client.GetAsync($"/api/inventory/lots/{lotId}", token), token);
        Assert.Equal(3, after.GetProperty("quantityOnHand").GetInt64());
        Assert.Equal(0, after.GetProperty("sellableQuantity").GetInt64());
        var history = await OkAsync(await client.GetAsync(route + "/history?pageSize=2", token), token);
        Assert.Equal("STOCKTAKE_COMPLETED", history.GetProperty("items")[0].GetProperty("action").GetString());
        Assert.True(history.GetProperty("totalCount").GetInt64() >= 5);
    }

    private static Guid Id(JsonElement value) => value.GetProperty("id").GetGuid();
}
