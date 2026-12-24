using System.Net;
using System.Net.Http.Json;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using static AgriSage.IntegrationTests.Api.DamagedDeliveryGoodsEndToEndTests;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

// 2026-12-25: a confirmed disposal and an approved stocktake wiped the whole/loose counts of a counted lot, so nothing of it
// could be sold until it was counted again. The lot holds 50 boxes of 20 bottles, nothing loose.
public sealed class CountedLotStockDocumentsEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact]
    public async Task An_approved_stocktake_keeps_the_counts_staff_entered_and_the_lot_still_sells()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var otherLotId = await CountInBoxesAsync(e, token); // 5 boxes of 20
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);

        var sheet = await OkAsync(await owner.PostAsJsonAsync("/api/stocktakes", new { note = "Đếm cuối tháng" }, token), token);
        var url = $"/api/stocktakes/{sheet.GetProperty("id").GetGuid()}";
        sheet = await OkAsync(await owner.PostAsync($"{url}/start", null, token), token);
        // 49 boxes + 13 bottles, and 6 boxes + 4 bottles
        var counts = sheet.GetProperty("items").EnumerateArray().Select(i => new
        {
            itemId = i.GetProperty("id").GetGuid(),
            countedQuantity = i.GetProperty("inventoryLotId").GetGuid() == otherLotId ? 124L : 993L,
            reasonCode = "STOCKTAKE_DIFFERENCE",
        }).ToArray();
        await OkAsync(await owner.PutAsJsonAsync($"{url}/counts", new { counts }, token), token);
        await OkAsync(await owner.PostAsync($"{url}/submit", null, token), token);
        await OkAsync(await owner.PostAsync($"{url}/complete", null, token), token);

        Assert.Equal((49L, 13L), await CountsAsync(e, e.LotId, token));
        Assert.Equal((6L, 4L), await CountsAsync(e, otherLotId, token));
        await SellOneAsync(e, owner, token);
    }

    [CreditDbFact]
    public async Task A_confirmed_disposal_of_a_counted_lot_keeps_its_counts_and_the_lot_still_sells()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        await CountInBoxesAsync(e, token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);

        var request = await OkAsync(await owner.PostAsJsonAsync("/api/inventory/disposals",
            new { inventoryLotId = e.LotId, quantityBase = 3L, reasonCode = "DAMAGED", operationKey = Guid.NewGuid() }, token), token);
        await OkAsync(await owner.PostAsync($"/api/inventory/disposals/{request.GetProperty("id").GetGuid()}/confirm", null, token), token);

        Assert.Equal((49L, 17L), await CountsAsync(e, e.LotId, token));
        await SellOneAsync(e, owner, token);
    }

    [CreditDbFact]
    public async Task A_disposal_takes_the_boxes_and_bottles_named_on_the_request()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        await CountInBoxesAsync(e, token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        Task<HttpResponseMessage> Send(long quantity, long? whole, long? loose) => owner.PostAsJsonAsync("/api/inventory/disposals", new
        {
            inventoryLotId = e.LotId, quantityBase = quantity, reasonCode = "DAMAGED", operationKey = Guid.NewGuid(),
            wholePackageCount = whole, looseBaseQuantity = loose,
        }, token);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(43, 2, 4)).StatusCode); // 2 × 20 + 4 is not 43
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(43, 2, null)).StatusCode);

        var request = await OkAsync(await Send(43, 2, 3), token);
        Assert.Equal((2L, 3L, "BOX"), (request.GetProperty("wholePackageCount").GetInt64(),
            request.GetProperty("looseBaseQuantity").GetInt64(), request.GetProperty("packageUnit").GetString()));
        Assert.Equal((50L, 0L), await CountsAsync(e, e.LotId, token)); // nothing leaves before the owner confirms
        var done = await OkAsync(await owner.PostAsync($"/api/inventory/disposals/{request.GetProperty("id").GetGuid()}/confirm", null, token), token);
        Assert.Equal("COMPLETED", done.GetProperty("status").GetString());
        Assert.Equal((47L, 17L), await CountsAsync(e, e.LotId, token));
        var list = await OkAsync(await owner.GetAsync("/api/inventory/disposals", token), token);
        Assert.Equal(2L, list.GetProperty("items")[0].GetProperty("wholePackageCount").GetInt64());
    }

    private static async Task SellOneAsync(CreditTestDatabase e, HttpClient owner, CancellationToken token)
    {
        var sale = await owner.PostAsJsonAsync("/api/counter-sales/checkout", new
        {
            operationKey = Guid.NewGuid(),
            order = new
            {
                customerType = "REGISTERED", farmerProfileId = e.FarmerId, settlementType = "COD", fulfillmentType = "DELIVERY",
                deliveryAddress = new { recipientName = "Farmer Test", recipientPhone = "0912345678", addressLine = "Ap 3", province = "Can Tho" },
                items = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 1 } },
            },
        }, token);
        Assert.True(sale.IsSuccessStatusCode, await sale.Content.ReadAsStringAsync(token));
    }
}
