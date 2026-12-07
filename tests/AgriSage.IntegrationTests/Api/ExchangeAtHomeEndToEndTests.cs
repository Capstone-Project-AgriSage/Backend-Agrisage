using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Returns.Enums;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

// EXCHANGES.md "exchange at home" end to end: a delivery staff member collects the old goods (pickup attempts), the store
// inspects and settles, and the replacement goes out as a delivery note. Money: a cheaper replacement is refunded in cash
// by the driver (signature) or by bank transfer (screenshot); a dearer one waits for the Farmer's payment. Each Farmer
// buys 4 bottles of 1.000.000 đ and exchanges 2; the credit regression also covers unpaid/part-paid orders.
// Every call goes through HTTP.
public sealed class ExchangeAtHomeEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [CreditDbFact]
    public async Task Credit_exchange_settlement_preserves_completed_returns_and_is_idempotent()
    {
        var token = TestContext.Current.CancellationToken;
        foreach (var atHome in new[] { true, false })
        foreach (var paidAmount in new[] { 0m, 3_000_000m })
        {
            await using var e = await CreditTestDatabase.StartAsync(token);
            await using var host = Start(factory, e);
            var (owner, farmer, driver, driverMemberId, _) = await ActorsAsync(host, e, token);
            using (owner) using (farmer) using (driver)
            {
                var sold = await SoldAndPaidAsync(farmer, owner, e, token, paidAmount);
                var extra = atHome ? (object)new { method = "AT_HOME", pickupAddress = new
                    { recipientName = "Khách kiểm thử", recipientPhone = "0918234567", addressLine = "Ấp 4", province = "Cần Thơ" } }
                    : new { method = "IN_STORE" };
                var created = await OkAsync(await farmer.PostAsJsonAsync("/api/me/exchanges", sold.Request(1, extra), token), token);
                var id = created.GetProperty("id").GetGuid();
                await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/approve", null, token), token);
                if (atHome)
                {
                    var assigned = await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/assign-pickup",
                        new { storeMemberId = driverMemberId }, token), token);
                    var pickup = assigned.GetProperty("return").GetProperty("collection").GetProperty("pickups")[0].GetProperty("id").GetGuid();
                    await OkAsync(await driver.PostAsJsonAsync($"/api/return-pickups/{pickup}/picked-up",
                        new { proofImageUrl = await UploadAsync(driver, token) }, token), token);
                }
                var received = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/receive", null, token), token);
                foreach (var item in received.GetProperty("return").GetProperty("items").EnumerateArray())
                    await OkAsync(await owner.PutAsJsonAsync($"/api/exchanges/{id}/items/{item.GetProperty("id").GetGuid()}/inspection",
                        new { conditionStatus = "RESELLABLE" }, token), token);
                var ready = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/complete-inspection", null, token), token);
                var debtReduction = Math.Min(4_000_000m - paidAmount, 2_000_000m);
                var expectedDifference = 1_000_000m - (2_000_000m - debtReduction);
                Assert.Equal(debtReduction, ready.GetProperty("return").GetProperty("totalDebtAdjustment").GetDecimal());
                Assert.Equal(expectedDifference, ready.GetProperty("difference").GetDecimal());
                var beforeStatus = paidAmount == 0 ? "COMPLETED" : "PARTIALLY_RESOLVED";
                Assert.Equal(beforeStatus, ready.GetProperty("return").GetProperty("status").GetString());
                var completedAt = ready.GetProperty("return").GetProperty("completedAt").Clone();
                var request = new { confirmedDifference = expectedDifference, settlementReference = "TEST-CREDIT-EXCHANGE",
                    lots = new[] { new { replacementItemId = ready.GetProperty("replacements")[0].GetProperty("id").GetGuid(),
                        inventoryLotId = e.LotId, baseQuantity = 1L } } };
                var settled = await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete", request, token), token);
                Assert.Equal("COMPLETED", settled.GetProperty("status").GetString());
                Assert.Equal("COMPLETED", settled.GetProperty("return").GetProperty("status").GetString());
                if (paidAmount == 0)
                    Assert.Equal(completedAt.GetString(), settled.GetProperty("return").GetProperty("completedAt").GetString());
                var replacement = settled.GetProperty("replacement");
                Assert.Equal(atHome && expectedDifference > 0 ? "PENDING_CONFIRMATION" : atHome ? "CONFIRMED" : "COMPLETED",
                    replacement.GetProperty("orderStatus").GetString());
                Assert.Equal(atHome ? expectedDifference : 0m, replacement.GetProperty("remainingToPay").GetDecimal());
                var retried = await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete", request, token), token);
                Assert.Equal(settled.GetProperty("replacementOrderId").GetGuid(), retried.GetProperty("replacementOrderId").GetGuid());
                using var scope = e.Scope();
                var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
                var returnId = sold.ReturnIdOf(settled);
                Assert.Single(await db.DebtTransactions.AsNoTracking().Where(t => t.SalesReturnId == returnId).ToListAsync(token));
                Assert.Equal(4_000_000m - paidAmount - debtReduction,
                    await db.DebtAccounts.Where(a => a.Id == e.AccountId).Select(a => a.CurrentBalance).SingleAsync(token));
                Assert.Equal(atHome ? 998 : 997,
                    await db.InventoryLotBalances.Where(b => b.InventoryLotId == e.LotId).Select(b => b.QuantityOnHand).SingleAsync(token));
                Assert.Equal(paidAmount == 0 ? 0 : 1, await db.Refunds.CountAsync(r => r.SalesReturnId == returnId, token));
            }
        }
    }

    [CreditDbFact]
    public async Task A_cheaper_replacement_is_collected_settled_and_delivered_with_the_cash_signed_for()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var (owner, farmer, driver, driverMemberId, driverUserId) = await ActorsAsync(host, e, token);
        using (owner) using (farmer) using (driver)
        {
            var sold = await SoldAndPaidAsync(farmer, owner, e, token);
            var address = (await OkAsync(await farmer.PostAsJsonAsync("/api/me/addresses", new
            {
                recipientName = "Nguyễn Văn Hùng", recipientPhone = "0918234567", addressLine = "Ấp Thới Thuận",
                ward = "Xã Thới Lai", province = "Cần Thơ", addressType = "FARM",
            }, token), token)).GetProperty("id").GetGuid();

            // The Farmer asks for an exchange at home: 2 bottles back, 1 new; the refund comes in cash by default.
            var created = await OkAsync(await farmer.PostAsJsonAsync("/api/me/exchanges",
                sold.Request(1, new { method = "AT_HOME", pickupAddressId = address }), token), token);
            var id = created.GetProperty("id").GetGuid();
            Assert.Equal("AT_HOME", created.GetProperty("method").GetString());
            Assert.Equal("CASH_ON_DELIVERY", created.GetProperty("refundMethod").GetString());
            Assert.Equal("STAFF_PICKUP", created.GetProperty("return").GetProperty("collection").GetProperty("method").GetString());
            await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/approve", null, token), token);

            // Nobody has collected the goods: the store cannot receive them yet. A driver collects them with a photo.
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsync($"/api/exchanges/{id}/receive", null, token)).StatusCode);
            var assigned = await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/assign-pickup",
                new { storeMemberId = driverMemberId, scheduledAt = DateTimeOffset.UtcNow.AddHours(2), note = "Gọi trước" }, token), token);
            var pickup = Assert.Single(assigned.GetProperty("return").GetProperty("collection").GetProperty("pickups").EnumerateArray());
            var mine = Assert.Single((await OkAsync(await driver.GetAsync("/api/return-pickups", token), token)).GetProperty("items").EnumerateArray());
            Assert.Equal("EXCHANGE", mine.GetProperty("kind").GetString());
            await OkAsync(await driver.PostAsJsonAsync($"/api/return-pickups/{pickup.GetProperty("id").GetGuid()}/picked-up",
                new { proofImageUrl = await UploadAsync(driver, token) }, token), token);
            var settled = await InspectAndCompleteAsync(owner, id, -1_000_000m, new { confirmedDifference = -1_000_000m }, token);

            // Settled: the replacement is a confirmed DELIVERY order to the pickup address; the cash refund waits for the driver.
            var replacement = settled.GetProperty("replacement");
            Assert.Equal("COMPLETED", settled.GetProperty("status").GetString());
            Assert.Equal("DELIVERY", replacement.GetProperty("fulfillmentType").GetString());
            Assert.Equal("CONFIRMED", replacement.GetProperty("orderStatus").GetString());
            Assert.Equal(0m, replacement.GetProperty("remainingToPay").GetDecimal());
            Assert.NotEqual("COMPLETED", settled.GetProperty("return").GetProperty("status").GetString());
            var replacementId = replacement.GetProperty("orderId").GetGuid();
            var order = await OkAsync(await owner.GetAsync($"/api/orders/{replacementId}", token), token);
            Assert.Equal("Ấp Thới Thuận", order.GetProperty("deliveryAddress").GetProperty("addressLine").GetString());
            // The replacement holds exchange credit: it is never cancelled.
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/orders/{replacementId}/cancel",
                new { reason = "Thử hủy" }, token)).StatusCode);

            // An ordinary delivery note carries the cash to hand over.
            var delivery = await DeliveryAsync(owner, driver, order, driverUserId, token);
            var deliveryId = delivery.GetProperty("id").GetGuid();
            Assert.Equal(1_000_000m, delivery.GetProperty("cashRefund").GetProperty("amount").GetDecimal());
            Assert.Equal("PENDING", delivery.GetProperty("cashRefund").GetProperty("status").GetString());
            var attempt = await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{deliveryId}/attempts", new { }, token), token);
            var allocation = delivery.GetProperty("items")[0].GetProperty("allocations")[0].GetProperty("id").GetGuid();
            object Complete(bool handedOver, string? signature) => new
            {
                items = new[] { new { allocationId = allocation, deliveredBaseQuantity = 1L } },
                receiverName = "Nguyễn Văn Hùng", proofImageUrl = UploadAsync(driver, token).GetAwaiter().GetResult(),
                cashHandedOver = handedOver, signatureImageUrl = signature,
            };
            var url = $"/api/deliveries/{deliveryId}/attempts/{attempt.GetProperty("id").GetGuid()}/complete";
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await driver.PostAsJsonAsync(url, Complete(true, null), token)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity,
                (await driver.PostAsJsonAsync(url, Complete(false, await UploadAsync(driver, token)), token)).StatusCode);
            var signature = await UploadAsync(driver, token);
            var delivered = await OkAsync(await driver.PostAsJsonAsync(url, Complete(true, signature), token), token);
            Assert.Equal("DELIVERED", delivered.GetProperty("status").GetString());
            Assert.Equal("COMPLETED", delivered.GetProperty("cashRefund").GetProperty("status").GetString());

            // The refund was signed for, the exchange's return is complete, and the stock moved only once each way.
            var after = await OkAsync(await farmer.GetAsync($"/api/me/exchanges/{id}", token), token);
            Assert.Equal("COMPLETED", after.GetProperty("return").GetProperty("status").GetString());
            Assert.Equal("COMPLETED", after.GetProperty("replacement").GetProperty("orderStatus").GetString());
            using var s = e.Scope();
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var cash = await db.Refunds.AsNoTracking().SingleAsync(f => f.SalesReturnId == sold.ReturnIdOf(after)
                && f.RefundMethod == RefundMethod.Cash, token);
            Assert.Equal((RefundStatus.Completed, signature, delivery.GetProperty("deliveryNumber").GetString()),
                (cash.Status, cash.ProofFileUrl, cash.ExternalReference));
            // 1000 received − 4 sold + 2 restocked − 1 delivered.
            Assert.Equal(997, await db.InventoryLotBalances.AsNoTracking().Where(b => b.InventoryLotId == e.LotId)
                .Select(b => b.QuantityOnHand).SingleAsync(token));
            var history = (await OkAsync(await owner.GetAsync($"/api/exchanges/{id}", token), token)).GetProperty("history");
            Assert.Contains(history.EnumerateArray(), h => h.GetProperty("action").GetString() == "EXCHANGE_ASSIGN_PICKUP"
                && h.GetProperty("actorName").GetString() is { Length: > 0 });
            Assert.All((await OkAsync(await farmer.GetAsync($"/api/me/exchanges/{id}", token), token)).GetProperty("history").EnumerateArray(),
                h => Assert.Equal(JsonValueKind.Null, h.GetProperty("actorName").ValueKind));
        }
    }

    [CreditDbFact]
    public async Task A_bank_transfer_refund_needs_the_screenshot_and_keeps_the_bank_details_private()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var (owner, farmer, driver, driverMemberId, _) = await ActorsAsync(host, e, token);
        using (owner) using (farmer) using (driver)
        {
            var sold = await SoldAndPaidAsync(farmer, owner, e, token);
            var bank = new { bankName = "Vietcombank", accountNumber = "0123456789", accountHolder = "NGUYEN VAN HUNG" };
            var created = await OkAsync(await farmer.PostAsJsonAsync("/api/me/exchanges", sold.Request(1, new
            {
                method = "AT_HOME", refundMethod = "BANK_TRANSFER", refundBank = bank,
                pickupAddress = new { recipientName = "Nguyễn Văn Hùng", recipientPhone = "0918234567", addressLine = "Ấp 3", province = "Cần Thơ" },
            }), token), token);
            var id = created.GetProperty("id").GetGuid();
            Assert.Equal("0123456789", created.GetProperty("refundBank").GetProperty("accountNumber").GetString());
            Assert.DoesNotContain("0123456789", await (await owner.GetAsync("/api/exchanges", token)).Content.ReadAsStringAsync(token));
            await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/approve", null, token), token);
            var pickup = (await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/assign-pickup",
                new { storeMemberId = driverMemberId }, token), token)).GetProperty("return").GetProperty("collection")
                .GetProperty("pickups")[0].GetProperty("id").GetGuid();
            await OkAsync(await driver.PostAsJsonAsync($"/api/return-pickups/{pickup}/picked-up",
                new { proofImageUrl = await UploadAsync(driver, token) }, token), token);

            // The store transfers 1.000.000 đ and attaches the screenshot and its reference; without them nothing settles.
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await InspectThenCompleteAsync(owner, id,
                new { confirmedDifference = -1_000_000m, settlementReference = "FT2612020001" }, token)).StatusCode);
            var screenshot = await UploadAsync(owner, token);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete",
                new { confirmedDifference = -1_000_000m, refundProofUrl = screenshot }, token)).StatusCode);
            var settled = await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete",
                new { confirmedDifference = -1_000_000m, settlementReference = "FT2612020001", refundProofUrl = screenshot }, token), token);
            Assert.Equal("COMPLETED", settled.GetProperty("return").GetProperty("status").GetString());
            Assert.Equal("FT2612020001", settled.GetProperty("settlementReference").GetString());
            Assert.Equal("CONFIRMED", settled.GetProperty("replacement").GetProperty("orderStatus").GetString());

            using var s = e.Scope();
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var transfer = await db.Refunds.AsNoTracking().SingleAsync(f => f.SalesReturnId == sold.ReturnIdOf(settled)
                && f.RefundMethod == RefundMethod.BankTransfer, token);
            Assert.Equal((RefundStatus.Completed, 1_000_000m, screenshot), (transfer.Status, transfer.Amount, transfer.ProofFileUrl));
            // Bank details never reach the audit trail (jsonb values, compared as text; the schema belongs to this test).
            var values = await db.AuditLogs.AsNoTracking().Select(a => new { a.NewValues, a.OldValues }).ToListAsync(token);
            Assert.NotEmpty(values);
            Assert.DoesNotContain(values, v => (v.NewValues ?? "").Contains("0123456789") || (v.OldValues ?? "").Contains("0123456789"));
            // No cash travels with this delivery.
            var order = await OkAsync(await owner.GetAsync($"/api/orders/{settled.GetProperty("replacement").GetProperty("orderId").GetGuid()}", token), token);
            var delivery = await OkAsync(await owner.PostAsJsonAsync("/api/deliveries", new
            {
                orderId = order.GetProperty("id").GetGuid(),
                items = new[] { new { orderItemId = order.GetProperty("items")[0].GetProperty("id").GetGuid(), plannedQuantity = 1L } },
            }, token), token);
            Assert.Equal(JsonValueKind.Null, delivery.GetProperty("cashRefund").ValueKind);
        }
    }

    [CreditDbFact]
    public async Task Staff_switch_to_at_home_and_a_dearer_replacement_waits_for_the_payment_before_confirmation()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var (owner, farmer, driver, driverMemberId, _) = await ActorsAsync(host, e, token);
        using (owner) using (farmer) using (driver)
        {
            var sold = await SoldAndPaidAsync(farmer, owner, e, token);
            // Requested in store (3 new bottles for 2 back), then the store collects them after all.
            var created = await OkAsync(await farmer.PostAsJsonAsync("/api/me/exchanges", sold.Request(3, new { }), token), token);
            var id = created.GetProperty("id").GetGuid();
            Assert.Equal("IN_STORE", created.GetProperty("method").GetString());
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/exchanges/{id}/assign-pickup",
                new { storeMemberId = driverMemberId }, token)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/exchanges/{id}/method",
                new { method = "AT_HOME" }, token)).StatusCode);
            var switched = await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/method", new
            {
                method = "AT_HOME",
                pickupAddress = new { recipientName = "Nguyễn Văn Hùng", recipientPhone = "0918234567", addressLine = "Ấp 4", province = "Cần Thơ" },
            }, token), token);
            Assert.Equal("AT_HOME", switched.GetProperty("method").GetString());
            Assert.Equal("Ấp 4", switched.GetProperty("return").GetProperty("collection").GetProperty("address")
                .GetProperty("addressLine").GetString());
            await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/approve", null, token), token);
            var pickup = (await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/assign-pickup",
                new { storeMemberId = driverMemberId }, token), token)).GetProperty("return").GetProperty("collection")
                .GetProperty("pickups")[0].GetProperty("id").GetGuid();
            await OkAsync(await driver.PostAsJsonAsync($"/api/return-pickups/{pickup}/picked-up",
                new { proofImageUrl = await UploadAsync(driver, token) }, token), token);
            // Picked up: the method is fixed.
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/exchanges/{id}/method",
                new { method = "IN_STORE" }, token)).StatusCode);

            var settled = await InspectAndCompleteAsync(owner, id, 1_000_000m, new { confirmedDifference = 1_000_000m }, token);
            var replacement = settled.GetProperty("replacement");
            var replacementId = replacement.GetProperty("orderId").GetGuid();
            Assert.Equal("PENDING_CONFIRMATION", replacement.GetProperty("orderStatus").GetString());
            Assert.Equal(1_000_000m, replacement.GetProperty("remainingToPay").GetDecimal());
            Assert.Equal(replacement.GetProperty("orderNumber").GetString(), settled.GetProperty("settlementReference").GetString());
            // The Farmer sees the same amount left to pay on the order (what payOS would charge) and is notified.
            var payments = await OkAsync(await farmer.GetAsync($"/api/me/orders/{replacementId}/payments", token), token);
            Assert.Equal(1_000_000m, payments.GetProperty("remainingToPay").GetDecimal());
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await farmer.PostAsJsonAsync($"/api/me/orders/{replacementId}/cancel",
                new { reason = "Không muốn trả thêm" }, token)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsync($"/api/orders/{replacementId}/confirm", null, token)).StatusCode);

            // Paid (here recorded by staff, as the payOS webhook would): the order is confirmed and can be delivered.
            await OkAsync(await owner.PostAsJsonAsync("/api/payments/cash",
                new { paymentContext = "ORDER_PAYMENT", amount = 1_000_000m, orderId = replacementId }, token), token);
            Assert.Equal("CONFIRMED", (await OkAsync(await owner.PostAsync($"/api/orders/{replacementId}/confirm", null, token), token))
                .GetProperty("status").GetString());
            using var s = e.Scope();
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var notice = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.Action == "EXCHANGE_PAYMENT_REQUIRED" && a.EntityId == replacementId, token);
            Assert.True(await db.NotificationOutbox.AsNoTracking().AnyAsync(o => o.AuditLogId == notice.Id, token));
        }
    }

    // User, 2026-12-03 (AfterSalesLock): a return locks the exchange (the rest can still be returned); an exchange locks
    // returns and further exchanges; after completion both orders stay locked (one successful exchange only).
    [CreditDbFact]
    public async Task A_return_locks_exchange_and_a_completed_exchange_locks_both_orders()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var (owner, farmer, driver, _, _) = await ActorsAsync(host, e, token);
        using (owner) using (farmer) using (driver)
        {
            var sold = await SoldAndPaidAsync(farmer, owner, e, token);
            var item = (await OkAsync(await farmer.GetAsync($"/api/me/orders/{sold.OrderId}/returnable", token), token)).GetProperty("items")[0];
            var line = new
            {
                orderItemId = item.GetProperty("orderItemId").GetGuid(), returnedBaseQuantity = 1L, reasonCode = "DAMAGED_PRODUCT",
                originalStockMovementItemId = item.GetProperty("sources")[0].GetProperty("originalStockMovementItemId").GetGuid(),
            };
            var returned = await OkAsync(await farmer.PostAsJsonAsync("/api/me/returns",
                new { orderId = sold.OrderId, reasonSummary = "Chai bị móp", items = new[] { line }, collectionMethod = "STAFF_PICKUP",
                    pickupAddress = new { recipientName = "Khách kiểm thử", recipientPhone = "0912345678", addressLine = "Ấp 4", province = "Cần Thơ" } }, token), token);
            var returnNumber = returned.GetProperty("returnNumber").GetString()!;

            // A return: no exchange any more, but the other 3 bottles can still be returned.
            var exchangeable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{sold.OrderId}/exchangeable", token), token);
            Assert.Contains($"đã có yêu cầu trả hàng ({returnNumber})", exchangeable.GetProperty("exchangeBlockedReason").GetString());
            Assert.Equal(0, exchangeable.GetProperty("items")[0].GetProperty("returnableBaseQuantity").GetInt64());
            Assert.Equal(HttpStatusCode.UnprocessableEntity,
                (await farmer.PostAsJsonAsync("/api/me/exchanges", sold.Request(1, new { }), token)).StatusCode);
            var returnable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{sold.OrderId}/returnable", token), token);
            Assert.Equal(JsonValueKind.Null, returnable.GetProperty("returnBlockedReason").ValueKind);
            Assert.Equal(3, returnable.GetProperty("items")[0].GetProperty("returnableBaseQuantity").GetInt64());

            // The return is cancelled: the exchange opens again. An exchange then locks returns and a second exchange.
            await OkAsync(await farmer.PostAsJsonAsync($"/api/me/returns/{returned.GetProperty("id").GetGuid()}/cancel",
                new { reason = "Đổi ý" }, token), token);
            var exchange = await OkAsync(await farmer.PostAsJsonAsync("/api/me/exchanges", sold.Request(1, new { }), token), token);
            var exchangeNumber = exchange.GetProperty("return").GetProperty("returnNumber").GetString()!;
            returnable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{sold.OrderId}/returnable", token), token);
            Assert.Contains($"đang có yêu cầu đổi hàng ({exchangeNumber})", returnable.GetProperty("returnBlockedReason").GetString());
            Assert.Equal(0, returnable.GetProperty("items")[0].GetProperty("returnableBaseQuantity").GetInt64());
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await farmer.PostAsJsonAsync("/api/me/returns",
                new { orderId = sold.OrderId, reasonSummary = "x", items = new[] { line }, collectionMethod = "STORE_DROP_OFF" }, token)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity,
                (await farmer.PostAsJsonAsync("/api/me/exchanges", sold.Request(1, new { }), token)).StatusCode);

            // Settled at the counter: the original order points to the replacement order.
            var id = exchange.GetProperty("id").GetGuid();
            await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/approve", null, token), token);
            await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/receive", null, token), token);
            var detail = await OkAsync(await owner.GetAsync($"/api/exchanges/{id}", token), token);
            foreach (var r in detail.GetProperty("return").GetProperty("items").EnumerateArray())
                await OkAsync(await owner.PutAsJsonAsync($"/api/exchanges/{id}/items/{r.GetProperty("id").GetGuid()}/inspection",
                    new { conditionStatus = "RESELLABLE" }, token), token);
            var ready = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/complete-inspection", null, token), token);
            var replacementLine = ready.GetProperty("replacements")[0];
            var done = await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete", new
            {
                confirmedDifference = ready.GetProperty("difference").GetDecimal(), settlementReference = "TEST-LOCK",
                lots = new[] { new { replacementItemId = replacementLine.GetProperty("id").GetGuid(), inventoryLotId = e.LotId, baseQuantity = 1L } },
            }, token), token);
            returnable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{sold.OrderId}/returnable", token), token);
            Assert.Contains("Mỗi đơn chỉ được đổi hàng một lần", returnable.GetProperty("returnBlockedReason").GetString());
            Assert.Equal(done.GetProperty("replacementOrderId").GetGuid(), returnable.GetProperty("replacementOrderId").GetGuid());
            exchangeable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{sold.OrderId}/exchangeable", token), token);
            Assert.StartsWith("Đơn hàng này đã đổi hàng thành công", exchangeable.GetProperty("exchangeBlockedReason").GetString());
            var replacementId = done.GetProperty("replacementOrderId").GetGuid();
            var replacementReturnable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{replacementId}/returnable", token), token);
            Assert.Contains("Mỗi đơn chỉ được đổi hàng một lần", replacementReturnable.GetProperty("returnBlockedReason").GetString());
            Assert.Equal(JsonValueKind.Null, replacementReturnable.GetProperty("replacementOrderId").ValueKind);
            Assert.All(replacementReturnable.GetProperty("items").EnumerateArray(),
                i => Assert.Equal(0, i.GetProperty("returnableBaseQuantity").GetInt64()));
            var replacementExchangeable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{replacementId}/exchangeable", token), token);
            Assert.Contains("Mỗi đơn chỉ được đổi hàng một lần", replacementExchangeable.GetProperty("exchangeBlockedReason").GetString());
        }
    }

    private static async Task<(HttpClient Owner, HttpClient Farmer, HttpClient Driver, Guid DriverMemberId, Guid DriverUserId)> ActorsAsync(
        EndToEndHost host, CreditTestDatabase e, CancellationToken token)
    {
        await host.GrantDefaultsAsync(RoleCode.Farmer, "FARMER", token);
        var driverUserId = await host.AddMemberAsync(RoleCode.DeliveryStaff, "DELIVERY_STAFF", "Tài xế A", token);
        var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        var farmer = await host.ClientAsync(e.FarmerUserId, "FARMER", token);
        var driver = await host.ClientAsync(driverUserId, "DELIVERY_STAFF", token);
        using var s = e.Scope();
        var memberId = await s.ServiceProvider.GetRequiredService<AgriSageDbContext>().StoreMembers.AsNoTracking()
            .Where(m => m.UserId == driverUserId).Select(m => m.Id).SingleAsync(token);
        return (owner, farmer, driver, memberId, driverUserId);
    }

    private sealed record Sold(Guid OrderId, Func<long, object, object> Request)
    {
        public Guid ReturnIdOf(JsonElement exchange) => exchange.GetProperty("return").GetProperty("id").GetGuid();
    }

    // 4 bottles at 1.000.000 đ, optionally part-paid in cash, then handed over; the request returns 2 for `newBottles`.
    private static async Task<Sold> SoldAndPaidAsync(HttpClient farmer, HttpClient owner, CreditTestDatabase e, CancellationToken token,
        decimal paidAmount = 4_000_000m)
    {
        await OkAsync(await farmer.PostAsJsonAsync("/api/me/cart/items",
            new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 4L }, token), token);
        var order = await OkAsync(await farmer.PostAsJsonAsync("/api/me/orders",
            new { source = "FARMER_MOBILE", settlementType = paidAmount == 4_000_000m ? "FULL_PAYMENT" : "CREDIT", fulfillmentType = "PICKUP" }, token), token);
        var orderId = order.GetProperty("id").GetGuid();
        if (paidAmount > 0)
            await OkAsync(await owner.PostAsJsonAsync("/api/payments/cash",
                new { paymentContext = "ORDER_PAYMENT", amount = paidAmount, orderId }, token), token);
        var confirmed = await OkAsync(await owner.PostAsync($"/api/orders/{orderId}/confirm", null, token), token);
        var orderItemId = confirmed.GetProperty("items")[0].GetProperty("id").GetGuid();
        await OkAsync(await owner.PostAsJsonAsync($"/api/orders/{orderId}/pickup", new
        {
            items = new[] { new { orderItemId, lots = new[] { new { inventoryLotId = e.LotId, baseQuantity = 4L } } } },
        }, token), token);
        var exchangeable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{orderId}/exchangeable", token), token);
        var source = exchangeable.GetProperty("items")[0].GetProperty("sources")[0].GetProperty("originalStockMovementItemId").GetGuid();
        return new Sold(orderId, (newBottles, extra) =>
        {
            var body = new Dictionary<string, object?>
            {
                ["orderId"] = orderId,
                ["requestKey"] = Guid.NewGuid(),
                ["reason"] = "Chai bị móp",
                ["items"] = new[] { new { orderItemId, returnedBaseQuantity = 2L, reasonCode = "DAMAGED_PRODUCT", originalStockMovementItemId = source } },
                ["replacements"] = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = newBottles } },
            };
            foreach (var p in extra.GetType().GetProperties()) body[p.Name] = p.GetValue(extra);
            return body;
        });
    }

    // Receive the collected goods, inspect them as resellable, finish the inspection (checking the difference), then settle.
    private static async Task<JsonElement> InspectAndCompleteAsync(HttpClient owner, Guid id, decimal difference, object complete,
        CancellationToken token)
    {
        var response = await InspectThenCompleteAsync(owner, id, complete, token, difference);
        return await OkAsync(response, token);
    }

    private static async Task<HttpResponseMessage> InspectThenCompleteAsync(HttpClient owner, Guid id, object complete,
        CancellationToken token, decimal? difference = null)
    {
        var received = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/receive", null, token), token);
        foreach (var item in received.GetProperty("return").GetProperty("items").EnumerateArray())
            await OkAsync(await owner.PutAsJsonAsync($"/api/exchanges/{id}/items/{item.GetProperty("id").GetGuid()}/inspection",
                new { conditionStatus = "RESELLABLE" }, token), token);
        var inspected = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/complete-inspection", null, token), token);
        if (difference is { } expected) Assert.Equal(expected, inspected.GetProperty("difference").GetDecimal());
        return await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete", complete, token);
    }

    // A delivery note for the whole replacement, assigned to the driver and dispatched.
    private static async Task<JsonElement> DeliveryAsync(HttpClient owner, HttpClient driver, JsonElement order, Guid driverUserId,
        CancellationToken token)
    {
        var note = await OkAsync(await owner.PostAsJsonAsync("/api/deliveries", new
        {
            orderId = order.GetProperty("id").GetGuid(),
            items = new[] { new { orderItemId = order.GetProperty("items")[0].GetProperty("id").GetGuid(), plannedQuantity = 1L } },
        }, token), token);
        var id = note.GetProperty("id").GetGuid();
        await OkAsync(await owner.PostAsJsonAsync($"/api/deliveries/{id}/assign", new { assignedToUserId = driverUserId }, token), token);
        await OkAsync(await owner.PostAsync($"/api/deliveries/{id}/dispatch", null, token), token);
        return await OkAsync(await driver.GetAsync($"/api/deliveries/{id}", token), token);
    }

    private static async Task<string> UploadAsync(HttpClient client, CancellationToken token)
    {
        using var photo = new MultipartFormDataContent();
        var bytes = new ByteArrayContent(Png);
        bytes.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        photo.Add(bytes, "file", "proof.png");
        return (await OkAsync(await client.PostAsync("/api/files/delivery-proofs", photo, token), token)).GetProperty("url").GetString()!;
    }
}
