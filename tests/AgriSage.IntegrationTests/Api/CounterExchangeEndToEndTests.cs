using System.Net;
using System.Net.Http.Json;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Pricing.Entities;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

public class CounterExchangeEndToEndTests(StaffHttpTests.StaffApiFactory factory) : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact]
    public Task Counter_handover_keeps_the_difference_unpaid_until_later_collection() => RunAsync(1_200_000m, "RESELLABLE");

    [CreditDbFact]
    public Task Counter_writeoff_does_not_refund_cash_until_the_refunds_page_records_it() => RunAsync(800_000m, "STORE_FAULT");

    [CreditDbFact]
    public Task Rejected_old_goods_cannot_receive_replacement_goods_or_money() => RunAsync(800_000m, "DAMAGED");

    private async Task RunAsync(decimal price, string condition)
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        Guid newProductId, newPackId, newLotId;
        using (var scope = e.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var old = await db.StoreProducts.Include(p => p.Product).SingleAsync(p => p.Id == e.StoreProductId, token);
            var unit = await db.ProductPackagings.Where(p => p.Id == e.PackagingId).Select(p => p.UnitId).SingleAsync(token);
            var list = await db.PriceListItems.Where(p => p.StoreProductId == e.StoreProductId).Select(p => p.PriceListId).FirstAsync(token);
            var product = new Product(old.Product.CategoryId, "COUNTER-NEW", "New counter product");
            var pack = product.AddPackaging(unit, 1, true, true, true, "ACTIVE", "Chai");
            var stocked = new StoreProduct(e.StoreId, product.Id);
            var lot = new InventoryLot(stocked.Id, "COUNTER-LOT", null, DateOnly.FromDateTime(DateTime.UtcNow).AddYears(1));
            lot.ReceiveStock(10, 100);
            db.AddRange(product, stocked, lot, new PriceListItem(list, stocked, pack, price));
            await db.SaveChangesAsync(token);
            newProductId = stocked.Id; newPackId = pack.Id; newLotId = lot.Id;
        }
        var original = await OkAsync(await owner.PostAsJsonAsync("/api/orders", new {
            customerType = "REGISTERED", farmerProfileId = e.FarmerId, settlementType = "FULL_PAYMENT", fulfillmentType = "PICKUP",
            items = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 2L } }
        }, token), token);
        var orderId = original.GetProperty("id").GetGuid();
        var paid = await OkAsync(await owner.PostAsJsonAsync("/api/payments/cash", new { paymentContext = "ORDER_PAYMENT", orderId, amount = original.GetProperty("totalAmount").GetDecimal() }, token), token);
        await OkAsync(await owner.PostAsync($"/api/orders/{orderId}/confirm", null, token), token);
        var orderItemId = original.GetProperty("items")[0].GetProperty("id").GetGuid();
        await OkAsync(await owner.PostAsJsonAsync($"/api/orders/{orderId}/pickup", new { items = new[] { new { orderItemId, lots = new[] { new { inventoryLotId = e.LotId, baseQuantity = 2L } } } } }, token), token);
        var eligibility = await OkAsync(await owner.GetAsync($"/api/orders/{orderId}/exchangeable", token), token);
        var source = eligibility.GetProperty("items")[0].GetProperty("sources")[0].GetProperty("originalStockMovementItemId").GetGuid();
        var exchange = await OkAsync(await owner.PostAsJsonAsync("/api/exchanges", new {
            orderId, requestKey = Guid.NewGuid(), reason = "Counter exchange", method = "IN_STORE",
            items = new[] { new { orderItemId, returnedBaseQuantity = 1L, reasonCode = "OTHER", originalStockMovementItemId = source } }, replacements = Array.Empty<object>()
        }, token), token);
        var id = exchange.GetProperty("id").GetGuid(); var returnId = exchange.GetProperty("return").GetProperty("id").GetGuid();
        Assert.Empty(exchange.GetProperty("replacements").EnumerateArray());
        await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/approve", null, token), token);
        exchange = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/receive", null, token), token);
        var lineId = exchange.GetProperty("return").GetProperty("items")[0].GetProperty("id").GetGuid();
        await OkAsync(await owner.PutAsJsonAsync($"/api/exchanges/{id}/items/{lineId}/inspection", new { conditionStatus = condition, inspectionNote = "Store accepts responsibility" }, token), token);
        exchange = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/complete-inspection", null, token), token);
        if (condition == "DAMAGED")
        {
            Assert.Equal("REJECTED", exchange.GetProperty("status").GetString());
            Assert.Null(exchange.GetProperty("replacementOrderId").GetString());
            using var scope = e.Scope();
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            Assert.Equal(1, await db.Orders.CountAsync(token));
            Assert.Equal(998, (await db.InventoryLotBalances.SingleAsync(b => b.InventoryLotId == e.LotId, token)).QuantityOnHand);
            return;
        }
        Assert.True(exchange.GetProperty("counterInspectionPending").GetBoolean());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PutAsJsonAsync($"/api/exchanges/{id}/replacements", new {
            replacements = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 1L } }
        }, token)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PutAsJsonAsync($"/api/exchanges/{id}/replacements", new {
            replacements = new[] { new { storeProductId = newProductId, productPackagingId = newPackId, quantity = 11L } }
        }, token)).StatusCode);
        var selection = new { replacements = new[] { new { storeProductId = newProductId, productPackagingId = newPackId, quantity = 1L } } };
        exchange = await OkAsync(await owner.PutAsJsonAsync($"/api/exchanges/{id}/replacements", selection, token), token);
        // Clear/reselect the same product without deleting history or violating its unique index.
        await OkAsync(await owner.PutAsJsonAsync($"/api/exchanges/{id}/replacements", new { replacements = Array.Empty<object>() }, token), token);
        exchange = await OkAsync(await owner.PutAsJsonAsync($"/api/exchanges/{id}/replacements", selection, token), token);
        var difference = exchange.GetProperty("difference").GetDecimal();
        Assert.Equal(price - 1_000_000m, difference);
        var replacementItemId = exchange.GetProperty("replacements")[0].GetProperty("id").GetGuid();
        var completion = new { confirmedDifference = difference, lots = new[] { new { replacementItemId, inventoryLotId = newLotId, baseQuantity = 1L } } };
        using (var scope = e.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var lot = await db.InventoryLots.SingleAsync(l => l.Id == newLotId, token); lot.ChangeStatus(InventoryLotStatus.Blocked); await db.SaveChangesAsync(token);
        }
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete", completion, token)).StatusCode);
        using (var scope = e.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            Assert.Equal(998, (await db.InventoryLotBalances.SingleAsync(b => b.InventoryLotId == e.LotId, token)).QuantityOnHand);
            Assert.Equal(1, await db.Orders.CountAsync(token));
            var lot = await db.InventoryLots.SingleAsync(l => l.Id == newLotId, token); lot.ChangeStatus(InventoryLotStatus.Active); await db.SaveChangesAsync(token);
        }
        exchange = await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete", completion, token), token);
        Assert.Equal("COMPLETED", exchange.GetProperty("status").GetString());
        async Task CheckOutstanding(decimal expected)
        {
            var detail = await OkAsync(await owner.GetAsync($"/api/exchanges/{id}", token), token);
            var page = await OkAsync(await owner.GetAsync($"/api/exchanges?orderId={orderId}", token), token);
            Assert.Equal(expected, page.GetProperty("items")[0].GetProperty("counterOutstanding").GetDecimal());
            Assert.Equal(difference > 0 ? expected : 0, detail.GetProperty("replacement").GetProperty("remainingToPay").GetDecimal());
            Assert.True(detail.GetProperty("deferredCounterSettlement").GetBoolean());
            Assert.Equal(expected, detail.GetProperty("counterOutstanding").GetDecimal());
        }
        await CheckOutstanding(Math.Abs(difference));
        var replacementId = exchange.GetProperty("replacementOrderId").GetGuid();
        Assert.All(exchange.GetProperty("return").GetProperty("refunds").EnumerateArray(), r => Assert.Equal("EXCHANGE_CREDIT", r.GetProperty("refundMethod").GetString()));
        var totals = await OkAsync(await owner.GetAsync($"/api/exchanges?orderId={orderId}", token), token);
        Assert.Equal(0, totals.GetProperty("summary").GetProperty("receivedAmount").GetDecimal());
        Assert.Equal(0, totals.GetProperty("summary").GetProperty("refundedAmount").GetDecimal());
        var summary = await OkAsync(await owner.GetAsync($"/api/orders/{replacementId}/payments", token), token);
        Assert.Equal(Math.Max(difference, 0), summary.GetProperty("remainingToPay").GetDecimal());
        if (difference > 0)
        {
            Assert.True(summary.GetProperty("canCollectExchangeDifference").GetBoolean());
            var part = new { paymentContext = "ORDER_PAYMENT", orderId = replacementId, amount = difference / 2 };
            await OkAsync(await owner.PostAsJsonAsync("/api/payments/cash", part, token), token);
            await CheckOutstanding(difference / 2);
            // Two distinct collection intents race for the last half. The loser must not post.
            var race = await Task.WhenAll(owner.PostAsJsonAsync("/api/payments/cash", part, token),
                owner.PostAsJsonAsync("/api/payments/cash", part, token));
            await OkAsync(Assert.Single(race, response => response.IsSuccessStatusCode), token);
            Assert.Single(race, response => response.StatusCode == HttpStatusCode.UnprocessableEntity);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync("/api/payments/cash", part, token)).StatusCode);
            summary = await OkAsync(await owner.GetAsync($"/api/orders/{replacementId}/payments", token), token);
            Assert.Equal(0, summary.GetProperty("remainingToPay").GetDecimal());
        }
        else
        {
            var list = await OkAsync(await owner.GetAsync("/api/returns?includeExchangeRefunds=true", token), token);
            Assert.Contains(list.GetProperty("items").EnumerateArray(), r => r.GetProperty("id").GetGuid() == returnId);
            var request = new { refundMethod = "CASH", amount = -difference, originalPaymentId = paid.GetProperty("id").GetGuid() };
            var route = $"/api/returns/{returnId}/refunds";
            var race = await Task.WhenAll(owner.PostAsJsonAsync(route, request, token), owner.PostAsJsonAsync(route, request, token));
            var refund = await OkAsync(Assert.Single(race, response => response.IsSuccessStatusCode), token);
            Assert.Single(race, response => response.StatusCode == HttpStatusCode.UnprocessableEntity);
            await CheckOutstanding(-difference);
            var duplicate = await owner.PostAsJsonAsync($"/api/returns/{returnId}/refunds",
                new { refundMethod = "CASH", amount = -difference, originalPaymentId = paid.GetProperty("id").GetGuid() }, token);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, duplicate.StatusCode);
            await OkAsync(await owner.PostAsJsonAsync($"/api/returns/{returnId}/refunds/{refund.GetProperty("id").GetGuid()}/complete", new { }, token), token);
        }
        using (var scope = e.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            Assert.Equal(condition == "RESELLABLE" ? 999 : 998, (await db.InventoryLotBalances.SingleAsync(b => b.InventoryLotId == e.LotId, token)).QuantityOnHand);
            Assert.Equal(9, (await db.InventoryLotBalances.SingleAsync(b => b.InventoryLotId == newLotId, token)).QuantityOnHand);
        }
        await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete", completion, token), token);
        await CheckOutstanding(0m);
        totals = await OkAsync(await owner.GetAsync($"/api/exchanges?orderId={orderId}", token), token);
        Assert.Equal(difference, totals.GetProperty("summary").GetProperty("netReceivedAmount").GetDecimal());
    }
}
