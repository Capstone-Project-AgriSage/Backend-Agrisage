using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Domain.Common;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

// FLOW_2 §8 (2026-12-24): one of three bottles on the truck is damaged. It goes back to the store, is written off there, and
// the order gets sound goods on a new note. The lot's average cost does not fit 6 decimals, as after real receipts.
public sealed class DamagedDeliveryGoodsEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact]
    public async Task Damaged_goods_are_received_written_off_and_replaced_on_a_new_note()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        await MakeUnevenCostAsync(e, token);
        var driverId = await host.AddMemberAsync(RoleCode.DeliveryStaff, "DELIVERY_STAFF", "Driver", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var driver = await host.ClientAsync(driverId, "DELIVERY_STAFF", token);
        var (orderId, orderItemId, deliveryId, incidentId) = await PartialWithDamageAsync(e, owner, driver, driverId, token);
        var incident = $"/api/deliveries/{deliveryId}/incidents/{incidentId}";

        // With the goods still on the truck nothing can be written off, and "back to store" cannot close the incident.
        await RefusedAsync(owner, $"{incident}/write-off", new { }, "Receive and inspect", token);
        await RefusedAsync(owner, $"{incident}/resolve", new { resolutionType = "RETURN_TO_STORE" }, "Receive the driver's goods", token);

        await OkAsync(await owner.PostAsJsonAsync($"/api/deliveries/{deliveryId}/receive-remainder",
            new { reason = "Tài xế mang hàng về", receivedAll = true }, token), token);
        Assert.Equal((1000L, 2L), await BalanceAsync(e, token)); // 1001 − 1 delivered; two reserved for the order

        var resolved = await OkAsync(await owner.PostAsJsonAsync($"{incident}/write-off", new { }, token), token);
        Assert.Equal("RESOLVED", resolved.GetProperty("status").GetString());
        Assert.Equal("REPLACE_GOODS", resolved.GetProperty("resolutionType").GetString());
        Assert.Equal((999L, 2L), await BalanceAsync(e, token));

        var note = await OkAsync(await owner.PostAsJsonAsync("/api/deliveries", new
        {
            orderId, items = new[] { new { orderItemId, plannedQuantity = 2L } }, assignedToUserId = driverId, operationKey = Guid.NewGuid(),
        }, token), token);
        note = await OkAsync(await owner.PostAsync($"/api/deliveries/{note.GetProperty("id").GetGuid()}/dispatch", null, token), token);
        Assert.Equal("OUT_FOR_DELIVERY", note.GetProperty("status").GetString());
        Assert.Equal((997L, 0L), await BalanceAsync(e, token));
    }

    // An incident closed as "back to store" before this rule existed: the note must not leave again with the damaged goods.
    [CreditDbFact]
    public async Task Damaged_goods_taken_back_do_not_leave_again_but_goods_found_sound_do()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var driverId = await host.AddMemberAsync(RoleCode.DeliveryStaff, "DELIVERY_STAFF", "Driver", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var driver = await host.ClientAsync(driverId, "DELIVERY_STAFF", token);

        var (_, _, sound, soundIncident) = await PartialWithDamageAsync(e, owner, driver, driverId, token);
        await OkAsync(await owner.PostAsJsonAsync($"/api/deliveries/{sound}/incidents/{soundIncident}/resolve",
            new { resolutionType = "NO_ACTION", resolutionNote = "Chỉ móp hộp, hàng còn tốt" }, token), token);
        await OkAsync(await owner.PostAsync($"/api/deliveries/{sound}/dispatch", null, token), token);

        var (_, _, damaged, damagedIncident) = await PartialWithDamageAsync(e, owner, driver, driverId, token);
        using (var scope = e.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            await db.Database.ExecuteSqlAsync($"UPDATE delivery_incidents SET status = 'RESOLVED', resolution_type = 'RETURN_TO_STORE', resolved_at = now(), resolved_by = {e.User.UserId!.Value} WHERE id = {damagedIncident}", token);
        }

        var refused = await owner.PostAsync($"/api/deliveries/{damaged}/dispatch", null, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("go back to the store", await refused.Content.ReadAsStringAsync(token));
    }

    // Three bottles sent COD: one handed over and paid, one reported damaged, one sound; the attempt ends as a part.
    private static async Task<(Guid OrderId, Guid OrderItemId, Guid DeliveryId, Guid IncidentId)> PartialWithDamageAsync(
        CreditTestDatabase e, HttpClient owner, HttpClient driver, Guid driverId, CancellationToken token)
    {
        var order = await OkAsync(await owner.PostAsJsonAsync("/api/counter-sales/checkout", new
        {
            operationKey = Guid.NewGuid(),
            order = new
            {
                customerType = "REGISTERED", farmerProfileId = e.FarmerId, settlementType = "COD", fulfillmentType = "DELIVERY",
                deliveryAddress = new { recipientName = "Farmer Test", recipientPhone = "0912345678", addressLine = "Ap 3", province = "Can Tho" },
                items = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 3 } },
            },
        }, token), token);
        var orderId = order.GetProperty("id").GetGuid();
        var orderItemId = order.GetProperty("items")[0].GetProperty("id").GetGuid();
        var note = await OkAsync(await owner.PostAsJsonAsync("/api/deliveries", new
        {
            orderId, items = new[] { new { orderItemId, plannedQuantity = 3L } }, assignedToUserId = driverId, operationKey = Guid.NewGuid(),
        }, token), token);
        var deliveryId = note.GetProperty("id").GetGuid();
        var allocationId = note.GetProperty("items")[0].GetProperty("allocations")[0].GetProperty("id").GetGuid();
        await OkAsync(await owner.PostAsync($"/api/deliveries/{deliveryId}/dispatch", null, token), token);
        var attemptId = (await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{deliveryId}/attempts", new { }, token), token))
            .GetProperty("id").GetGuid();
        var incident = await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{deliveryId}/incidents", new
        {
            incidentType = "DAMAGED", description = "Hộp bị ẩm", deliveryAttemptId = attemptId, allocationId, affectedBaseQuantity = 1L,
        }, token), token);
        await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{deliveryId}/attempts/{attemptId}/complete", new
        {
            items = new[] { new { allocationId, deliveredBaseQuantity = 1L } }, receiverName = "Farmer Test",
            proofImageUrl = "https://cdn.example.com/2026/12/0123456789abcdef0123456789abcdef.jpg",
            failureReasonCode = "DAMAGED", codCashCollected = 1_000_000,
        }, token), token);
        return (orderId, orderItemId, deliveryId, incident.GetProperty("id").GetGuid());
    }

    private static async Task MakeUnevenCostAsync(CreditTestDatabase e, CancellationToken token)
    {
        using var scope = e.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var lot = await db.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == e.LotId, token);
        lot.ReceiveStock(1, 700_000);
        await db.SaveChangesAsync(token);
        // What three bottles take out of the lot must not divide by three within 6 decimals, or the test proves nothing.
        var issued = CostRounding.RoundUnitCost(lot.Balance.TotalCostValue * 3 / lot.Balance.QuantityOnHand) / 3;
        Assert.NotEqual(CostRounding.RoundUnitCost(issued), issued);
    }

    private static async Task RefusedAsync(HttpClient client, string url, object body, string detail, CancellationToken token)
    {
        var response = await client.PostAsJsonAsync(url, body, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(detail, JsonDocument.Parse(await response.Content.ReadAsStringAsync(token)).RootElement.GetProperty("detail").GetString());
    }

    private static async Task<(long OnHand, long Reserved)> BalanceAsync(CreditTestDatabase e, CancellationToken token)
    {
        using var scope = e.Scope();
        var balance = await scope.ServiceProvider.GetRequiredService<AgriSageDbContext>().InventoryLotBalances.AsNoTracking()
            .SingleAsync(b => b.InventoryLotId == e.LotId, token);
        return (balance.QuantityOnHand, balance.QuantityReserved);
    }
}
