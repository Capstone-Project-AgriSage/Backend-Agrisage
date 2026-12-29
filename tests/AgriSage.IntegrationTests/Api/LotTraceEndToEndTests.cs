using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

// FLOW_4 §3.1 over HTTP: one lot received from a supplier, then a counter sale, a return and goods on a truck.
public sealed class LotTraceEndToEndTests(StaffHttpTests.StaffApiFactory factory) : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact]
    public async Task A_lot_shows_its_supplier_and_who_still_holds_goods_of_it()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Sale Staff", token);
        var driverId = await host.AddMemberAsync(RoleCode.DeliveryStaff, "DELIVERY_STAFF", "Driver", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        using var driver = await host.ClientAsync(driverId, "DELIVERY_STAFF", token);

        // 200 bottles of lot TR-01 arrive; the fixture's own lot (no movement behind it) is blocked, so every sale uses TR-01.
        var supplier = await OkAsync(await owner.PostAsJsonAsync("/api/suppliers", new { name = "Công ty Vật tư Miền Tây", phoneNumber = "0292382000" }, token), token);
        var receipt = await OkAsync(await owner.PostAsJsonAsync("/api/goods-receipts", new
        {
            supplierId = supplier.GetProperty("id").GetGuid(), receivedAt = e.Clock.UtcNow, supplierInvoiceNumber = "HD-778",
            items = new[]
            {
                new
                {
                    storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, receivedQuantity = 200L,
                    purchaseUnitCost = 100_000m, supplierLotNumber = "TR-01", expiryDate = "2028-06-30",
                },
            },
        }, token), token);
        var receiptUrl = $"/api/goods-receipts/{receipt.GetProperty("id").GetGuid()}";
        await OkAsync(await owner.PostAsync($"{receiptUrl}/submit", null, token), token);
        await OkAsync(await owner.PostAsync($"{receiptUrl}/confirm", null, token), token);
        await OkAsync(await owner.PostAsJsonAsync($"/api/inventory/lots/{e.LotId}/status", new { status = "BLOCKED" }, token), token);
        var lotId = Assert.Single((await OkAsync(await owner.GetAsync("/api/inventory/lots?search=TR-01", token), token))
            .GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();

        var walkIn = await SellAsync(owner, e, new { customerType = "WALK_IN", customerName = "Khách lẻ", settlementType = "FULL_PAYMENT", fulfillmentType = "PICKUP", items = Items(e, 5) }, true, token);
        var farmerOrder = await SellAsync(owner, e, new { customerType = "REGISTERED", farmerProfileId = e.FarmerId, settlementType = "FULL_PAYMENT", fulfillmentType = "PICKUP", items = Items(e, 8) }, true, token);
        // Three of the farmer's eight come back in good condition.
        var returnable = await OkAsync(await owner.GetAsync($"/api/orders/{farmerOrder}/returnable", token), token);
        var line = returnable.GetProperty("items")[0];
        var created = await OkAsync(await owner.PostAsJsonAsync("/api/returns", new
        {
            orderId = farmerOrder, reasonSummary = "Mua dư",
            items = new[]
            {
                new
                {
                    orderItemId = line.GetProperty("orderItemId").GetGuid(), returnedBaseQuantity = 3L, reasonCode = "WRONG_PRODUCT",
                    originalStockMovementItemId = line.GetProperty("sources")[0].GetProperty("originalStockMovementItemId").GetGuid(),
                },
            },
        }, token), token);
        var url = $"/api/returns/{created.GetProperty("id").GetGuid()}";
        await OkAsync(await owner.PostAsync($"{url}/approve", null, token), token);
        await OkAsync(await owner.PostAsync($"{url}/receive", null, token), token);
        await OkAsync(await owner.PutAsJsonAsync($"{url}/items/{created.GetProperty("items")[0].GetProperty("id").GetGuid()}/inspection",
            new { conditionStatus = "RESELLABLE" }, token), token);
        await OkAsync(await owner.PostAsync($"{url}/complete-inspection", null, token), token);

        // Four more are on a truck: out of the store, not yet with the customer.
        var cod = await SellAsync(owner, e, new
        {
            customerType = "REGISTERED", farmerProfileId = e.FarmerId, settlementType = "COD", fulfillmentType = "DELIVERY",
            deliveryAddress = new { recipientName = "Farmer Test", recipientPhone = "0912345678", addressLine = "Ấp 3", province = "Cần Thơ" },
            items = Items(e, 4),
        }, false, token);
        var order = await OkAsync(await owner.GetAsync($"/api/orders/{cod}", token), token);
        var note = await OkAsync(await owner.PostAsJsonAsync("/api/deliveries", new
        {
            orderId = cod, items = new[] { new { orderItemId = order.GetProperty("items")[0].GetProperty("id").GetGuid(), plannedQuantity = 4L } },
            assignedToUserId = driverId, operationKey = Guid.NewGuid(),
        }, token), token);
        await OkAsync(await owner.PostAsync($"/api/deliveries/{note.GetProperty("id").GetGuid()}/dispatch", null, token), token);

        var trace = await OkAsync(await staff.GetAsync($"/api/inventory/lots/{lotId}/trace", token), token);
        Assert.Equal("BOTTLE", trace.GetProperty("baseUnit").GetString());
        var from = Assert.Single(trace.GetProperty("receipts").EnumerateArray());
        Assert.Equal(("Công ty Vật tư Miền Tây", "0292382000", "HD-778", 200L), (from.GetProperty("supplierName").GetString(),
            from.GetProperty("supplierPhone").GetString(), from.GetProperty("supplierInvoiceNumber").GetString(), from.GetProperty("quantity").GetInt64()));
        Totals(trace, received: 200, issued: 17, restocked: 3, inDelivery: 4, withCustomers: 10, unrecorded: 0, onHand: 186);
        var orders = trace.GetProperty("orders").GetProperty("items").EnumerateArray().ToDictionary(o => o.GetProperty("orderId").GetGuid());
        Assert.Equal(3, orders.Count);
        Assert.Equal((5L, 0L, 0L, 5L), Quantities(orders[walkIn]));
        Assert.Equal((8L, 3L, 0L, 5L), Quantities(orders[farmerOrder]));
        Assert.Equal((4L, 0L, 4L, 0L), Quantities(orders[cod]));
        Assert.Equal(("Farmer Test", "0912345678"), (orders[farmerOrder].GetProperty("customerName").GetString(), orders[farmerOrder].GetProperty("customerPhone").GetString()));

        // Whom to call: the goods on the truck can simply be stopped, so that order is not listed.
        var holding = await OkAsync(await staff.GetAsync($"/api/inventory/lots/{lotId}/trace?holdingOnly=true&pageSize=1", token), token);
        Assert.Equal(2, holding.GetProperty("orders").GetProperty("totalCount").GetInt32());
        Assert.Equal(farmerOrder, Assert.Single(holding.GetProperty("orders").GetProperty("items").EnumerateArray()).GetProperty("orderId").GetGuid());
        Assert.Equal(3, holding.GetProperty("totals").GetProperty("orderCount").GetInt32());

        // The fixture's lot has 1000 bottles and no movement at all.
        Totals(await OkAsync(await owner.GetAsync($"/api/inventory/lots/{e.LotId}/trace", token), token), 0, 0, 0, 0, 0, 1000, 1000);

        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/inventory/lots/{Guid.NewGuid()}/trace", token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync($"/api/inventory/lots/{lotId}/trace?pageSize=1000", token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.GetAsync($"/api/inventory/lots/{lotId}/trace", token)).StatusCode);

        // Customers are named here, so a stock-only account is refused although it may read lots.
        using (var scope = e.Scope())
            await scope.ServiceProvider.GetRequiredService<AgriSageDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE role_permissions SET is_granted = false WHERE permission_id = (SELECT id FROM permissions WHERE code = 'ORDERS.READ') AND role_id = (SELECT id FROM roles WHERE code = 'SALES_STAFF')", token);
        using var stockOnly = await host.ClientAsync(staffId, "SALES_STAFF", token);
        await OkAsync(await stockOnly.GetAsync($"/api/inventory/lots/{lotId}", token), token);
        Assert.Equal(HttpStatusCode.Forbidden, (await stockOnly.GetAsync($"/api/inventory/lots/{lotId}/trace", token)).StatusCode);
    }

    private static object[] Items(CreditTestDatabase e, long quantity) =>
        [new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity }];

    private static async Task<Guid> SellAsync(HttpClient client, CreditTestDatabase e, object order, bool handOver, CancellationToken token)
    {
        e.Clock.UtcNow = e.Clock.UtcNow.AddMinutes(1);
        return (await OkAsync(await client.PostAsJsonAsync("/api/counter-sales/checkout",
            new { operationKey = Guid.NewGuid(), collectCash = handOver, handOver, order }, token), token)).GetProperty("id").GetGuid();
    }

    private static (long, long, long, long) Quantities(JsonElement o) => (o.GetProperty("issued").GetInt64(),
        o.GetProperty("returned").GetInt64(), o.GetProperty("inDelivery").GetInt64(), o.GetProperty("withCustomer").GetInt64());

    private static void Totals(JsonElement trace, long received, long issued, long restocked, long inDelivery, long withCustomers,
        long unrecorded, long onHand)
    {
        var t = trace.GetProperty("totals");
        long Of(string name) => t.GetProperty(name).GetInt64();
        Assert.Equal((received, issued, restocked, inDelivery, withCustomers, unrecorded, onHand), (Of("received"), Of("issued"),
            Of("restocked"), Of("inDelivery"), Of("withCustomers"), Of("unrecorded"), Of("onHand")));
    }
}
