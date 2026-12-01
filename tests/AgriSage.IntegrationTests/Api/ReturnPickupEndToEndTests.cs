using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

// FLOW_4 §6a end to end: the receive step of a return has two ways. A Farmer's app request is collected by a driver
// (STORE_PICKUP); staff may switch to the customer bringing the goods (CUSTOMER_DROP_OFF). Drivers see only their own
// pickups, confirm with a photo, and RECEIVED is still confirmed by store staff. Every call goes through HTTP with the
// real JWT validation, permission evaluator and DI container.
public sealed class ReturnPickupEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [CreditDbFact]
    public async Task A_farmer_return_is_collected_by_a_driver_then_received_at_the_store()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        await host.GrantDefaultsAsync(RoleCode.Farmer, "FARMER", token);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Sale Staff", token);
        var driverAId = await host.AddMemberAsync(RoleCode.DeliveryStaff, "DELIVERY_STAFF", "Tài xế A", token);
        var driverBId = await host.AddMemberAsync(RoleCode.DeliveryStaff, "DELIVERY_STAFF", "Tài xế B", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var farmer = await host.ClientAsync(e.FarmerUserId, "FARMER", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        using var driverA = await host.ClientAsync(driverAId, "DELIVERY_STAFF", token);
        using var driverB = await host.ClientAsync(driverBId, "DELIVERY_STAFF", token);

        var (orderId, request) = await SoldAndReturnableAsync(farmer, owner, e, token);
        var address = await OkAsync(await farmer.PostAsJsonAsync("/api/me/addresses", new
        {
            recipientName = "Nguyễn Văn Hùng", recipientPhone = "0918234567", addressLine = "Ấp Thới Thuận",
            ward = "Xã Thới Lai", province = "Cần Thơ", addressType = "FARM",
        }, token), token);
        var addressId = address.GetProperty("id").GetGuid();

        // The Farmer's request is collected by the store, at the address they chose.
        var requested = await OkAsync(await farmer.PostAsJsonAsync("/api/me/returns", request(addressId), token), token);
        var returnId = requested.GetProperty("id").GetGuid();
        Assert.Equal("STORE_PICKUP", requested.GetProperty("receiveMethod").GetString());
        Assert.Equal(addressId, requested.GetProperty("pickupAddressId").GetGuid());
        await OkAsync(await owner.PostAsync($"/api/returns/{returnId}/approve", null, token), token);
        var approved = await OkAsync(await staff.GetAsync($"/api/returns/{returnId}", token), token);
        Assert.Equal("Ấp Thới Thuận", approved.GetProperty("suggestedPickupContact").GetProperty("addressLine").GetString());
        Assert.Empty(approved.GetProperty("pickups").EnumerateArray());

        // Nobody has collected the goods yet, so staff cannot receive them.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staff.PostAsync($"/api/returns/{returnId}/receive", null, token)).StatusCode);

        // Only an active delivery staff member can be sent, and not for a time already gone.
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await staff.PostAsJsonAsync($"/api/returns/{returnId}/pickup", Pickup(staffId), token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await staff.PostAsJsonAsync($"/api/returns/{returnId}/pickup", Pickup(driverAId, DateTimeOffset.UtcNow.AddHours(-2)), token)).StatusCode);
        var assigned = await OkAsync(await staff.PostAsJsonAsync($"/api/returns/{returnId}/pickup", Pickup(driverAId), token), token);
        var first = Assert.Single(assigned.GetProperty("pickups").EnumerateArray());
        Assert.Equal("ASSIGNED", first.GetProperty("status").GetString());
        Assert.Equal("Tài xế A", first.GetProperty("assignedToName").GetString());
        var firstId = first.GetProperty("id").GetGuid();

        // Each driver sees only their own pickups, with what to collect and no prices.
        Assert.Empty((await OkAsync(await driverB.GetAsync("/api/return-pickups", token), token)).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await driverB.GetAsync($"/api/return-pickups/{firstId}", token)).StatusCode);
        var mine = Assert.Single((await OkAsync(await driverA.GetAsync("/api/return-pickups", token), token)).GetProperty("items").EnumerateArray());
        Assert.Equal(1, mine.GetProperty("itemCount").GetInt32());
        var detail = await OkAsync(await driverA.GetAsync($"/api/return-pickups/{firstId}", token), token);
        Assert.Equal(2, detail.GetProperty("items")[0].GetProperty("returnedBaseQuantity").GetInt64());
        Assert.False(detail.GetProperty("items")[0].TryGetProperty("unitPrice", out _));

        // A photo of the goods is required, and it must be one uploaded to the store.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await driverA.PostAsJsonAsync($"/api/return-pickups/{firstId}/picked-up", new { proofImageUrl = "" }, token)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await driverA.PostAsJsonAsync($"/api/return-pickups/{firstId}/picked-up",
            new { proofImageUrl = "https://example.test/not-ours.png" }, token)).StatusCode);

        // Another driver takes over: the first pickup is cancelled and kept. Driver A still sees it, cancelled, and can no
        // longer act on it.
        var changed = await OkAsync(await staff.PutAsJsonAsync($"/api/returns/{returnId}/pickup", Pickup(driverBId), token), token);
        Assert.Equal(["ASSIGNED", "CANCELLED"], changed.GetProperty("pickups").EnumerateArray().Select(p => p.GetProperty("status").GetString()));
        Assert.Equal("CANCELLED", (await OkAsync(await driverA.GetAsync($"/api/return-pickups/{firstId}", token), token))
            .GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await driverA.PostAsJsonAsync($"/api/return-pickups/{firstId}/fail",
            new { reason = "Không phải việc của tôi" }, token)).StatusCode);

        // Driver B finds nobody home; the store sends driver B again, who collects the goods with a photo.
        var secondId = changed.GetProperty("pickups")[0].GetProperty("id").GetGuid();
        var failed = await OkAsync(await driverB.PostAsJsonAsync($"/api/return-pickups/{secondId}/fail",
            new { reason = "Khách vắng nhà" }, token), token);
        Assert.Equal("FAILED", failed.GetProperty("status").GetString());
        var waiting = await OkAsync(await staff.GetAsync("/api/returns?pickupStatus=FAILED", token), token);
        Assert.Equal(returnId, Assert.Single(waiting.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var again = await OkAsync(await staff.PostAsJsonAsync($"/api/returns/{returnId}/pickup", Pickup(driverBId), token), token);
        var thirdId = again.GetProperty("pickups")[0].GetProperty("id").GetGuid();
        var photo = await UploadAsync(driverB, token);
        var collected = await OkAsync(await driverB.PostAsJsonAsync($"/api/return-pickups/{thirdId}/picked-up",
            new { proofImageUrl = photo }, token), token);
        Assert.Equal("PICKED_UP", collected.GetProperty("status").GetString());
        Assert.Equal("APPROVED", collected.GetProperty("returnStatus").GetString());

        // The driver holds the goods: the return cannot be cancelled; staff receive them at the store.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staff.PostAsJsonAsync($"/api/returns/{returnId}/cancel",
            new { reason = "Khách đổi ý" }, token)).StatusCode);
        Assert.Equal("RECEIVED", (await OkAsync(await staff.PostAsync($"/api/returns/{returnId}/receive", null, token), token))
            .GetProperty("status").GetString());

        // The Farmer sees who came and when; the history keeps every pickup.
        var mineAsFarmer = await OkAsync(await farmer.GetAsync($"/api/me/returns/{returnId}", token), token);
        var pickups = mineAsFarmer.GetProperty("pickups").EnumerateArray().ToList();
        Assert.Equal(["PICKED_UP", "FAILED", "CANCELLED"], pickups.Select(p => p.GetProperty("status").GetString()));
        Assert.Equal("Tài xế B", pickups[0].GetProperty("assignedToName").GetString());
        Assert.Equal(photo, pickups[0].GetProperty("proofImageUrl").GetString());

        // Each event is audited and queued for the right people (drivers, the Farmer, the store team).
        using var s = e.Scope();
        var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var actions = await db.AuditLogs.AsNoTracking().Where(a => a.EntityId == returnId && a.Action.StartsWith("RETURN_PICKUP_"))
            .Select(a => a.Action).ToListAsync(token);
        Assert.Equal(3, actions.Count(a => a == "RETURN_PICKUP_ASSIGNED"));
        Assert.Equal(3, actions.Count(a => a == "RETURN_PICKUP_SCHEDULED"));
        Assert.Equal(1, actions.Count(a => a == "RETURN_PICKUP_CANCELLED"));
        Assert.Equal(1, actions.Count(a => a == "RETURN_PICKUP_FAILED"));
        Assert.Equal(1, actions.Count(a => a == "RETURN_PICKUP_COMPLETED"));
        var logIds = await db.AuditLogs.AsNoTracking().Where(a => a.EntityId == returnId && a.Action.StartsWith("RETURN_PICKUP_"))
            .Select(a => a.Id).ToListAsync(token);
        Assert.Equal(logIds.Count, await db.NotificationOutbox.AsNoTracking().CountAsync(o => logIds.Contains(o.AuditLogId), token));
        Assert.Equal(orderId, (await db.SalesReturns.AsNoTracking().SingleAsync(r => r.Id == returnId, token)).OrderId);
    }

    [CreditDbFact]
    public async Task Staff_switch_to_the_customer_bringing_the_goods_and_the_driver_is_called_off()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        await host.GrantDefaultsAsync(RoleCode.Farmer, "FARMER", token);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Sale Staff", token);
        var driverId = await host.AddMemberAsync(RoleCode.DeliveryStaff, "DELIVERY_STAFF", "Tài xế A", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var farmer = await host.ClientAsync(e.FarmerUserId, "FARMER", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        using var driver = await host.ClientAsync(driverId, "DELIVERY_STAFF", token);

        // A request made at the counter: the customer brings the goods.
        var (_, request) = await SoldAndReturnableAsync(farmer, owner, e, token);
        var created = await OkAsync(await staff.PostAsJsonAsync("/api/returns", request(null), token), token);
        var returnId = created.GetProperty("id").GetGuid();
        Assert.Equal("CUSTOMER_DROP_OFF", created.GetProperty("receiveMethod").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.PutAsJsonAsync($"/api/returns/{returnId}/receive-method",
            new { receiveMethod = "STORE_PICKUP" }, token)).StatusCode);
        await OkAsync(await owner.PostAsync($"/api/returns/{returnId}/approve", null, token), token);

        // The store sends a driver after all, then the customer turns up with the goods.
        await OkAsync(await staff.PostAsJsonAsync($"/api/returns/{returnId}/pickup", Pickup(driverId), token), token);
        var switched = await OkAsync(await staff.PutAsJsonAsync($"/api/returns/{returnId}/receive-method",
            new { receiveMethod = "CUSTOMER_DROP_OFF" }, token), token);
        Assert.Equal("CUSTOMER_DROP_OFF", switched.GetProperty("receiveMethod").GetString());
        var cancelled = Assert.Single(switched.GetProperty("pickups").EnumerateArray());
        Assert.Equal("CANCELLED", cancelled.GetProperty("status").GetString());
        Assert.Equal("Khách tự mang hàng đến cửa hàng.", cancelled.GetProperty("cancelReason").GetString());
        Assert.Equal("RECEIVED", (await OkAsync(await staff.PostAsync($"/api/returns/{returnId}/receive", null, token), token))
            .GetProperty("status").GetString());
        Assert.Equal("CANCELLED", Assert.Single((await OkAsync(await driver.GetAsync("/api/return-pickups", token), token))
            .GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
    }

    private static object Pickup(Guid driverUserId, DateTimeOffset? scheduledAt = null) => new
    {
        assignedToUserId = driverUserId,
        contactName = "Nguyễn Văn Hùng",
        contactPhone = "0918234567",
        addressLine = "Ấp Thới Thuận",
        ward = "Xã Thới Lai",
        province = "Cần Thơ",
        scheduledAt = scheduledAt ?? DateTimeOffset.UtcNow.AddHours(3),
        note = "Gọi trước khi đến",
    };

    // 4 bottles sold on credit to the Farmer and handed over at the counter; the request returns 2 of them.
    private static async Task<(Guid OrderId, Func<Guid?, object> Request)> SoldAndReturnableAsync(HttpClient farmer,
        HttpClient owner, CreditTestDatabase e, CancellationToken token)
    {
        await OkAsync(await farmer.PostAsJsonAsync("/api/me/cart/items",
            new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 4L }, token), token);
        var order = await OkAsync(await farmer.PostAsJsonAsync("/api/me/orders",
            new { source = "FARMER_MOBILE", settlementType = "CREDIT", fulfillmentType = "PICKUP" }, token), token);
        var orderId = order.GetProperty("id").GetGuid();
        var confirmed = await OkAsync(await owner.PostAsync($"/api/orders/{orderId}/confirm", null, token), token);
        var orderItemId = confirmed.GetProperty("items")[0].GetProperty("id").GetGuid();
        await OkAsync(await owner.PostAsJsonAsync($"/api/orders/{orderId}/pickup", new
        {
            items = new[] { new { orderItemId, lots = new[] { new { inventoryLotId = e.LotId, baseQuantity = 4L } } } },
        }, token), token);
        var returnable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{orderId}/returnable", token), token);
        var source = returnable.GetProperty("items")[0].GetProperty("sources")[0].GetProperty("originalStockMovementItemId").GetGuid();
        return (orderId, addressId => new
        {
            orderId,
            items = new[] { new { orderItemId, returnedBaseQuantity = 2L, reasonCode = "DAMAGED_PRODUCT", originalStockMovementItemId = source } },
            reasonSummary = "Chai bị móp",
            pickupAddressId = addressId,
        });
    }

    private static async Task<string> UploadAsync(HttpClient client, CancellationToken token)
    {
        using var photo = new MultipartFormDataContent();
        var bytes = new ByteArrayContent(Png);
        bytes.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        photo.Add(bytes, "file", "pickup.png");
        return (await OkAsync(await client.PostAsync("/api/files/delivery-proofs", photo, token), token)).GetProperty("url").GetString()!;
    }
}
