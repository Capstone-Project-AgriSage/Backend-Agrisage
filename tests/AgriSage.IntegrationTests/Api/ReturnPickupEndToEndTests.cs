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

// FLOW_4 §6 pickup attempts end to end, on top of the collection method: a Farmer who asks the store to collect gets
// one attempt per staff member sent; staff members see only their own attempts and confirm with a photo; RECEIVED is
// still confirmed at the store, and only once the goods were collected. Every call goes through HTTP with the real JWT
// validation, permission evaluator and DI container.
public sealed class ReturnPickupEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [CreditDbFact]
    public async Task A_staff_pickup_is_tried_until_the_goods_are_collected_then_received_at_the_store()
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
        var members = await MembersAsync(owner, token);

        var (orderId, request) = await SoldAndReturnableAsync(farmer, owner, e, token);
        var address = await OkAsync(await farmer.PostAsJsonAsync("/api/me/addresses", new
        {
            recipientName = "Nguyễn Văn Hùng", recipientPhone = "0918234567", addressLine = "Ấp Thới Thuận",
            ward = "Xã Thới Lai", province = "Cần Thơ", addressType = "FARM",
        }, token), token);
        var addressId = address.GetProperty("id").GetGuid();

        var requested = await OkAsync(await farmer.PostAsJsonAsync("/api/me/returns", request("STAFF_PICKUP", addressId, null), token), token);
        var returnId = requested.GetProperty("id").GetGuid();
        Assert.Equal("STAFF_PICKUP", requested.GetProperty("collection").GetProperty("method").GetString());
        Assert.Empty(requested.GetProperty("collection").GetProperty("pickups").EnumerateArray());
        await OkAsync(await owner.PostAsync($"/api/returns/{returnId}/approve", null, token), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/returns/{returnId}/collection-method",
            new { collectionMethod = "STORE_DROP_OFF" }, token)).StatusCode);

        // Nobody has collected the goods yet, so staff cannot receive them.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staff.PostAsync($"/api/returns/{returnId}/receive", null, token)).StatusCode);

        // Only an active delivery staff member can be sent, and not for a time already gone.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/returns/{returnId}/assign-pickup",
            Assign(await MemberOfAsync(e, staffId, token)), token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/returns/{returnId}/assign-pickup",
            Assign(members["Tài xế A"], DateTimeOffset.UtcNow.AddHours(-2)), token)).StatusCode);
        var assigned = await OkAsync(await owner.PostAsJsonAsync($"/api/returns/{returnId}/assign-pickup",
            Assign(members["Tài xế A"]), token), token);
        Assert.Equal("Tài xế A", assigned.GetProperty("collection").GetProperty("assignedTo").GetProperty("fullName").GetString());
        var first = Assert.Single(assigned.GetProperty("collection").GetProperty("pickups").EnumerateArray());
        Assert.Equal("ASSIGNED", first.GetProperty("status").GetString());
        Assert.Equal("Gọi trước khi đến", first.GetProperty("note").GetString());
        var firstId = first.GetProperty("id").GetGuid();

        // Each staff member sees only their own attempts, with what to collect, where, and no prices.
        Assert.Empty((await OkAsync(await driverB.GetAsync("/api/return-pickups", token), token)).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await driverB.GetAsync($"/api/return-pickups/{firstId}", token)).StatusCode);
        var mine = Assert.Single((await OkAsync(await driverA.GetAsync("/api/return-pickups", token), token)).GetProperty("items").EnumerateArray());
        Assert.Equal(1, mine.GetProperty("itemCount").GetInt32());
        Assert.Equal("Ấp Thới Thuận", mine.GetProperty("addressLine").GetString());
        Assert.Equal("0918234567", mine.GetProperty("contactPhone").GetString());
        var detail = await OkAsync(await driverA.GetAsync($"/api/return-pickups/{firstId}", token), token);
        Assert.Equal(2, detail.GetProperty("items")[0].GetProperty("returnedBaseQuantity").GetInt64());
        Assert.False(detail.GetProperty("items")[0].TryGetProperty("unitPrice", out _));

        // A photo of the goods is required, and it must be one uploaded to the store.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await driverA.PostAsJsonAsync($"/api/return-pickups/{firstId}/picked-up", new { proofImageUrl = "" }, token)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await driverA.PostAsJsonAsync($"/api/return-pickups/{firstId}/picked-up",
            new { proofImageUrl = "https://example.test/not-ours.png" }, token)).StatusCode);

        // Another staff member takes over: the first attempt is cancelled and kept; A can no longer act on it.
        var changed = await OkAsync(await owner.PostAsJsonAsync($"/api/returns/{returnId}/assign-pickup",
            Assign(members["Tài xế B"]), token), token);
        Assert.Equal(["ASSIGNED", "CANCELLED"], Statuses(changed));
        Assert.Equal("Đổi nhân viên đi lấy hàng.", changed.GetProperty("collection").GetProperty("pickups")[1]
            .GetProperty("cancelReason").GetString());
        Assert.Equal("CANCELLED", (await OkAsync(await driverA.GetAsync($"/api/return-pickups/{firstId}", token), token))
            .GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await driverA.PostAsJsonAsync($"/api/return-pickups/{firstId}/fail",
            new { reason = "Không phải việc của tôi" }, token)).StatusCode);

        // B finds nobody home: the attempt fails, nobody is assigned, and the list shows it; the store sends B again.
        var secondId = changed.GetProperty("collection").GetProperty("pickups")[0].GetProperty("id").GetGuid();
        Assert.Equal("FAILED", (await OkAsync(await driverB.PostAsJsonAsync($"/api/return-pickups/{secondId}/fail",
            new { reason = "Khách vắng nhà" }, token), token)).GetProperty("status").GetString());
        var afterFailure = await OkAsync(await farmer.GetAsync($"/api/me/returns/{returnId}", token), token);
        Assert.Equal(JsonValueKind.Null, afterFailure.GetProperty("collection").GetProperty("assignedTo").ValueKind);
        Assert.Equal("Khách vắng nhà", afterFailure.GetProperty("collection").GetProperty("pickups")[0].GetProperty("failureReason").GetString());
        var waiting = Assert.Single((await OkAsync(await staff.GetAsync("/api/returns?pickupStatus=FAILED", token), token))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(returnId, waiting.GetProperty("id").GetGuid());
        Assert.Equal("STAFF_PICKUP", waiting.GetProperty("collectionMethod").GetString());
        var again = await OkAsync(await owner.PostAsJsonAsync($"/api/returns/{returnId}/assign-pickup",
            Assign(members["Tài xế B"]), token), token);
        var thirdId = again.GetProperty("collection").GetProperty("pickups")[0].GetProperty("id").GetGuid();
        var photo = await UploadAsync(driverB, token);
        var collected = await OkAsync(await driverB.PostAsJsonAsync($"/api/return-pickups/{thirdId}/picked-up",
            new { proofImageUrl = photo }, token), token);
        Assert.Equal("PICKED_UP", collected.GetProperty("status").GetString());
        Assert.Equal("APPROVED", collected.GetProperty("returnStatus").GetString());

        // The staff member holds the goods: the return cannot be cancelled; staff receive them at the store.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staff.PostAsJsonAsync($"/api/returns/{returnId}/cancel",
            new { reason = "Khách đổi ý" }, token)).StatusCode);
        Assert.Equal("RECEIVED", (await OkAsync(await staff.PostAsync($"/api/returns/{returnId}/receive", null, token), token))
            .GetProperty("status").GetString());

        // The Farmer sees who came and every attempt, without the store's photo; staff see the photo.
        var asFarmer = await OkAsync(await farmer.GetAsync($"/api/me/returns/{returnId}", token), token);
        Assert.Equal(["PICKED_UP", "FAILED", "CANCELLED"], Statuses(asFarmer));
        var latest = asFarmer.GetProperty("collection").GetProperty("pickups")[0];
        Assert.Equal("Tài xế B", latest.GetProperty("assignedTo").GetProperty("fullName").GetString());
        Assert.Equal(JsonValueKind.Null, latest.GetProperty("proofImageUrl").ValueKind);
        Assert.Equal(photo, (await OkAsync(await staff.GetAsync($"/api/returns/{returnId}", token), token))
            .GetProperty("collection").GetProperty("pickups")[0].GetProperty("proofImageUrl").GetString());

        // Each event is audited and queued for the right people (staff members, the Farmer, the store team).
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
    public async Task Staff_switch_between_drop_off_and_pickup_and_the_staff_member_is_called_off()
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
        var members = await MembersAsync(owner, token);

        // The Farmer chooses to bring the goods; the store may still collect them.
        var (_, request) = await SoldAndReturnableAsync(farmer, owner, e, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await farmer.PostAsJsonAsync("/api/me/returns", request("STORE_DROP_OFF", null, null), token)).StatusCode);
        var created = await OkAsync(await owner.PostAsJsonAsync("/api/returns", request("STORE_DROP_OFF", null, null), token), token);
        var returnId = created.GetProperty("id").GetGuid();
        Assert.Equal("STORE_DROP_OFF", created.GetProperty("collection").GetProperty("method").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.PostAsJsonAsync($"/api/returns/{returnId}/collection-method",
            new { collectionMethod = "STORE_DROP_OFF" }, token)).StatusCode);
        await OkAsync(await owner.PostAsync($"/api/returns/{returnId}/approve", null, token), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/returns/{returnId}/assign-pickup",
            Assign(members["Tài xế A"]), token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync($"/api/returns/{returnId}/collection-method",
            new { collectionMethod = "STAFF_PICKUP" }, token)).StatusCode);

        var toPickup = await OkAsync(await staff.PostAsJsonAsync($"/api/returns/{returnId}/collection-method", new
        {
            collectionMethod = "STAFF_PICKUP",
            pickupAddress = new { recipientName = "Nguyễn Văn Hùng", recipientPhone = "0918234567", addressLine = "Ấp 2", province = "Cần Thơ" },
        }, token), token);
        Assert.Equal("Ấp 2", toPickup.GetProperty("collection").GetProperty("address").GetProperty("addressLine").GetString());
        await OkAsync(await owner.PostAsJsonAsync($"/api/returns/{returnId}/assign-pickup", Assign(members["Tài xế A"]), token), token);

        // The Farmer turns up with the goods after all: the staff member is called off and the goods are received.
        var switched = await OkAsync(await staff.PostAsJsonAsync($"/api/returns/{returnId}/collection-method",
            new { collectionMethod = "STORE_DROP_OFF" }, token), token);
        Assert.Equal("STORE_DROP_OFF", switched.GetProperty("collection").GetProperty("method").GetString());
        Assert.Equal(JsonValueKind.Null, switched.GetProperty("collection").GetProperty("address").ValueKind);
        var cancelled = Assert.Single(switched.GetProperty("collection").GetProperty("pickups").EnumerateArray());
        Assert.Equal("CANCELLED", cancelled.GetProperty("status").GetString());
        Assert.Equal("Khách tự mang hàng đến cửa hàng.", cancelled.GetProperty("cancelReason").GetString());
        Assert.Equal("RECEIVED", (await OkAsync(await staff.PostAsync($"/api/returns/{returnId}/receive", null, token), token))
            .GetProperty("status").GetString());
        Assert.Equal("CANCELLED", Assert.Single((await OkAsync(await driver.GetAsync("/api/return-pickups", token), token))
            .GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
    }

    [CreditDbFact]
    public async Task The_store_calls_off_an_attempt_and_cancelling_the_return_calls_off_the_next_one()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        await host.GrantDefaultsAsync(RoleCode.Farmer, "FARMER", token);
        var driverId = await host.AddMemberAsync(RoleCode.DeliveryStaff, "DELIVERY_STAFF", "Tài xế A", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var farmer = await host.ClientAsync(e.FarmerUserId, "FARMER", token);
        using var driver = await host.ClientAsync(driverId, "DELIVERY_STAFF", token);
        var members = await MembersAsync(owner, token);

        var (_, request) = await SoldAndReturnableAsync(farmer, owner, e, token);
        var created = await OkAsync(await farmer.PostAsJsonAsync("/api/me/returns", request("STAFF_PICKUP", null, new
        {
            recipientName = "Nguyễn Văn Hùng", recipientPhone = "0918234567", addressLine = "Ấp 3", province = "Cần Thơ",
        }), token), token);
        var returnId = created.GetProperty("id").GetGuid();
        await OkAsync(await owner.PostAsync($"/api/returns/{returnId}/approve", null, token), token);
        await OkAsync(await owner.PostAsJsonAsync($"/api/returns/{returnId}/assign-pickup", Assign(members["Tài xế A"]), token), token);
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.PostAsJsonAsync($"/api/returns/{returnId}/cancel-pickup",
            new { reason = "x" }, token)).StatusCode);
        var calledOff = await OkAsync(await owner.PostAsJsonAsync($"/api/returns/{returnId}/cancel-pickup",
            new { reason = "Hẹn lại tuần sau" }, token), token);
        Assert.Equal(["CANCELLED"], Statuses(calledOff));
        Assert.Equal(JsonValueKind.Null, calledOff.GetProperty("collection").GetProperty("assignedTo").ValueKind);

        await OkAsync(await owner.PostAsJsonAsync($"/api/returns/{returnId}/assign-pickup", Assign(members["Tài xế A"]), token), token);
        var cancelledReturn = await OkAsync(await owner.PostAsJsonAsync($"/api/returns/{returnId}/cancel",
            new { reason = "Khách không trả nữa" }, token), token);
        Assert.Equal("CANCELLED", cancelledReturn.GetProperty("status").GetString());
        Assert.Equal(["CANCELLED", "CANCELLED"], Statuses(cancelledReturn));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/returns/{returnId}/assign-pickup",
            Assign(members["Tài xế A"]), token)).StatusCode);
    }

    private static List<string?> Statuses(JsonElement salesReturn) =>
        salesReturn.GetProperty("collection").GetProperty("pickups").EnumerateArray().Select(p => p.GetProperty("status").GetString()).ToList();

    private static object Assign(Guid storeMemberId, DateTimeOffset? scheduledAt = null) => new
    {
        storeMemberId,
        scheduledAt = scheduledAt ?? DateTimeOffset.UtcNow.AddHours(3),
        note = "Gọi trước khi đến",
    };

    // Active delivery staff by name, as the assignee selector lists them.
    private static async Task<Dictionary<string, Guid>> MembersAsync(HttpClient owner, CancellationToken token) =>
        (await OkAsync(await owner.GetAsync("/api/returns/pickup-staff", token), token)).EnumerateArray()
            .ToDictionary(m => m.GetProperty("fullName").GetString()!, m => m.GetProperty("storeMemberId").GetGuid());

    private static async Task<Guid> MemberOfAsync(CreditTestDatabase e, Guid userId, CancellationToken token)
    {
        using var s = e.Scope();
        return await s.ServiceProvider.GetRequiredService<AgriSageDbContext>().StoreMembers.AsNoTracking()
            .Where(m => m.UserId == userId).Select(m => m.Id).SingleAsync(token);
    }

    // 4 bottles sold on credit to the Farmer and handed over at the counter; the request returns 2 of them.
    private static async Task<(Guid OrderId, Func<string, Guid?, object?, object> Request)> SoldAndReturnableAsync(
        HttpClient farmer, HttpClient owner, CreditTestDatabase e, CancellationToken token)
    {
        await OkAsync(await farmer.PostAsJsonAsync("/api/me/cart/items",
            new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 4L }, token), token);
        var order = await OkAsync(await farmer.PostAsJsonAsync("/api/me/orders",
            new { source = "FARMER_MOBILE", settlementType = "CREDIT", fulfillmentType = "PICKUP", creditPlan = await EndOfMonthPlanAsync(farmer, null, token) }, token), token);
        var orderId = order.GetProperty("id").GetGuid();
        var confirmed = await OkAsync(await owner.PostAsync($"/api/orders/{orderId}/confirm", null, token), token);
        var orderItemId = confirmed.GetProperty("items")[0].GetProperty("id").GetGuid();
        await OkAsync(await owner.PostAsJsonAsync($"/api/orders/{orderId}/pickup", new
        {
            items = new[] { new { orderItemId, lots = new[] { new { inventoryLotId = e.LotId, baseQuantity = 4L } } } },
        }, token), token);
        var returnable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{orderId}/returnable", token), token);
        var source = returnable.GetProperty("items")[0].GetProperty("sources")[0].GetProperty("originalStockMovementItemId").GetGuid();
        var evidence = await ReturnEvidenceFixture.UploadAsync(farmer, token);
        return (orderId, (method, addressId, typed) => new
        {
            evidenceImageUrl = evidence,
            orderId,
            items = new[] { new { orderItemId, returnedBaseQuantity = 2L, reasonCode = "DAMAGED_PRODUCT", originalStockMovementItemId = source } },
            reasonSummary = "Chai bị móp",
            collectionMethod = method,
            pickupAddressId = addressId,
            pickupAddress = typed,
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
