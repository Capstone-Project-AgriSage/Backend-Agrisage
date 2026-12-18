using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Returns.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Pricing.Entities;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

// EXCHANGES.md "exchange at home in one trip" (2026-12-07) end to end: approval creates the replacement DELIVERY order; the
// driver brings the new goods and takes the old ones in the same visit, after a store staff member checked them on a video
// call (named on the attempt). Money follows the original order (here paid in cash at the counter): a cheaper replacement
// is refunded in cash at the door (signature) or by bank transfer (screenshot, recorded afterwards); a dearer one waits for
// the Farmer's payment. Each Farmer paid 4 bottles of 1.000.000 đ and exchanges 2 of them (credit 2.000.000 đ).
// The credit regression (counter exchange) checks the 2026-12-07 rule: exchange credit pays the replacement first.
public sealed class ExchangeAtHomeEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [CreditDbFact]
    public async Task Replacement_check_and_required_photo_precede_owner_review_and_approval()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var (owner, farmer, driver, _, _) = await ActorsAsync(host, e, token);
        using (owner) using (farmer) using (driver)
        {
            var sold = await SoldAndPaidAsync(farmer, owner, e, token);
            // Exchange-only farmers can upload the shared evidence even without the permission to create returns.
            using (var scope = e.Scope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
                var roleId = await db.Roles.Where(r => r.Code == RoleCode.Farmer).Select(r => r.Id).SingleAsync(token);
                var permissionId = await db.Permissions.Where(p => p.Code == "MY_RETURNS.CREATE").Select(p => p.Id).SingleAsync(token);
                await db.RolePermissions.Where(r => r.RoleId == roleId && r.PermissionId == permissionId).ExecuteDeleteAsync(token);
            }
            var evidence = await ReturnEvidenceFixture.UploadAsync(farmer, token);
            foreach (var (client, route) in new[] { (farmer, "/api/me/exchanges"), (owner, "/api/exchanges") })
            {
                Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(route + "/check-replacements", new {
                    orderId = sold.OrderId, replacements = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 100_000_000L } }
                }, token)).StatusCode);
                Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(route + "/check-replacements", new {
                    orderId = sold.OrderId, replacements = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 1L } }
                }, token)).StatusCode);
            }
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await farmer.PostAsJsonAsync("/api/me/exchanges",
                sold.Request(1, new { evidenceImageUrl = (string?)null }), token)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await farmer.PostAsJsonAsync("/api/me/exchanges",
                sold.Request(1, new { evidenceImageUrl = "https://untrusted.test/fake.png" }), token)).StatusCode);
            var created = await OkAsync(await farmer.PostAsJsonAsync("/api/me/exchanges", sold.Request(1, new { evidenceImageUrl = evidence }), token), token);
            var id = created.GetProperty("id").GetGuid();
            var photo = created.GetProperty("return").GetProperty("evidenceImageUrl").GetString();
            Assert.False(string.IsNullOrWhiteSpace(photo));
            var reviewed = await OkAsync(await owner.GetAsync($"/api/exchanges/{id}", token), token);
            Assert.Equal(photo, reviewed.GetProperty("return").GetProperty("evidenceImageUrl").GetString());
            var approved = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/approve", null, token), token);
            Assert.Equal("APPROVED", approved.GetProperty("status").GetString());
            Assert.Equal(photo, approved.GetProperty("return").GetProperty("evidenceImageUrl").GetString());
        }
    }

    [CreditDbFact]
    public async Task A_three_product_order_can_exchange_only_A_for_kept_product_B()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var (owner, farmer, driver, _, _) = await ActorsAsync(host, e, token);
        using (owner) using (farmer) using (driver)
        {
            var a = await AddProductAsync(e, "PRODUCT-A", token);
            var c = await AddProductAsync(e, "PRODUCT-C", token);
            var products = new[] { a, new TestProduct(e.StoreProductId, e.PackagingId, e.LotId), c };
            foreach (var p in products)
                await OkAsync(await farmer.PostAsJsonAsync("/api/me/cart/items",
                    new { storeProductId = p.StoreProductId, productPackagingId = p.PackagingId, quantity = 1L }, token), token);
            var order = await OkAsync(await farmer.PostAsJsonAsync("/api/me/orders",
                new { source = "FARMER_MOBILE", settlementType = "FULL_PAYMENT", fulfillmentType = "PICKUP" }, token), token);
            var orderId = order.GetProperty("id").GetGuid();
            await OkAsync(await owner.PostAsJsonAsync("/api/payments/cash",
                new { paymentContext = "ORDER_PAYMENT", amount = 3_000_000m, orderId }, token), token);
            var confirmed = await OkAsync(await owner.PostAsync($"/api/orders/{orderId}/confirm", null, token), token);
            var lines = confirmed.GetProperty("items").EnumerateArray().ToArray();
            await OkAsync(await owner.PostAsJsonAsync($"/api/orders/{orderId}/pickup", new
            {
                items = lines.Select(i => new { orderItemId = i.GetProperty("id").GetGuid(), lots = new[] { new
                { inventoryLotId = products.Single(p => p.StoreProductId == i.GetProperty("storeProductId").GetGuid()).LotId, baseQuantity = 1L } } }).ToArray()
            }, token), token);
            var exchangeable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{orderId}/exchangeable", token), token);
            var selected = exchangeable.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("storeProductId").GetGuid() == a.StoreProductId);
            var selectedId = selected.GetProperty("orderItemId").GetGuid();
            var created = await OkAsync(await farmer.PostAsJsonAsync("/api/me/exchanges", new
            {
                orderId, requestKey = Guid.NewGuid(), reason = "Chỉ đổi A, giữ B và C", evidenceImageUrl = await ReturnEvidenceFixture.UploadAsync(farmer, token),
                items = new[] { new { orderItemId = selectedId, returnedBaseQuantity = 1L, reasonCode = "OTHER",
                    originalStockMovementItemId = selected.GetProperty("sources")[0].GetProperty("originalStockMovementItemId").GetGuid() } },
                replacements = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 1L } }
            }, token), token);
            Assert.Equal(selectedId, Assert.Single(created.GetProperty("return").GetProperty("items").EnumerateArray()).GetProperty("orderItemId").GetGuid());
            Assert.Equal(e.StoreProductId, Assert.Single(created.GetProperty("replacements").EnumerateArray()).GetProperty("storeProductId").GetGuid());
            var after = await OkAsync(await owner.GetAsync($"/api/orders/{orderId}", token), token);
            Assert.Equal(3, after.GetProperty("items").GetArrayLength());
            Assert.All(after.GetProperty("items").EnumerateArray(), i => Assert.Equal(1L, i.GetProperty("fulfilledBaseQuantity").GetInt64()));
        }
    }

    [CreditDbFact]
    public async Task Farmer_and_staff_cannot_replace_returned_goods_with_the_same_product()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var (owner, farmer, driver, _, _) = await ActorsAsync(host, e, token);
        using (owner) using (farmer) using (driver)
        {
            var sold = await SoldAndPaidAsync(farmer, owner, e, token);
            foreach (var (client, route) in new[] { (farmer, "/api/me/exchanges"), (owner, "/api/exchanges") })
            {
                var body = (Dictionary<string, object?>)sold.Request(1, new { });
                body["replacements"] = new[] { new { storeProductId = sold.OriginalProductId, productPackagingId = sold.OriginalPackagingId, quantity = 1L } };
                var response = await client.PostAsJsonAsync(route, body, token);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
                Assert.Contains("sản phẩm đang đem đổi", await response.Content.ReadAsStringAsync(token));
            }
        }
    }

    [CreditDbFact]
    public async Task Credit_exchange_settlement_preserves_completed_returns_and_is_idempotent()
    {
        // Counter exchange of a credit order, unpaid or part-paid: 2 bottles back (2.000.000 đ) for 1 new (1.000.000 đ).
        // 2026-12-07 rule: the exchange credit pays the replacement first; only the unused 1.000.000 đ reduces the debt.
        // An exchange at home is one trip now; its credit cases are in ExchangeOneTripDatabaseTests.
        var token = TestContext.Current.CancellationToken;
        foreach (var paidAmount in new[] { 0m, 3_000_000m })
        {
            await using var e = await CreditTestDatabase.StartAsync(token);
            await using var host = Start(factory, e);
            var (owner, farmer, driver, _, _) = await ActorsAsync(host, e, token);
            using (owner) using (farmer) using (driver)
            {
                var sold = await SoldAndPaidAsync(farmer, owner, e, token, paidAmount);
                var created = await OkAsync(await farmer.PostAsJsonAsync("/api/me/exchanges", sold.Request(1, new { method = "IN_STORE" }), token), token);
                var id = created.GetProperty("id").GetGuid();
                await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/approve", null, token), token);
                var received = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/receive", null, token), token);
                foreach (var item in received.GetProperty("return").GetProperty("items").EnumerateArray())
                    await OkAsync(await owner.PutAsJsonAsync($"/api/exchanges/{id}/items/{item.GetProperty("id").GetGuid()}/inspection",
                        new { conditionStatus = "RESELLABLE" }, token), token);
                var ready = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/complete-inspection", null, token), token);
                var debtReduction = Math.Min(4_000_000m - paidAmount, 1_000_000m);
                Assert.Equal(debtReduction, ready.GetProperty("return").GetProperty("totalDebtAdjustment").GetDecimal());
                var expectedDifference = ready.GetProperty("difference").GetDecimal();
                var completedBefore = ready.GetProperty("return").GetProperty("status").GetString() == "COMPLETED";
                var completedAt = ready.GetProperty("return").GetProperty("completedAt").Clone();
                var request = new { confirmedDifference = expectedDifference, settlementReference = "TEST-CREDIT-EXCHANGE",
                    lots = new[] { new { replacementItemId = ready.GetProperty("replacements")[0].GetProperty("id").GetGuid(),
                        inventoryLotId = e.LotId, baseQuantity = 1L } } };
                var settled = await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete", request, token), token);
                Assert.Equal("COMPLETED", settled.GetProperty("status").GetString());
                Assert.Equal("COMPLETED", settled.GetProperty("return").GetProperty("status").GetString());
                if (completedBefore)
                    Assert.Equal(completedAt.GetString(), settled.GetProperty("return").GetProperty("completedAt").GetString());
                Assert.Equal("COMPLETED", settled.GetProperty("replacement").GetProperty("orderStatus").GetString());
                Assert.Equal(0m, settled.GetProperty("replacement").GetProperty("remainingToPay").GetDecimal());
                var retried = await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete", request, token), token);
                Assert.Equal(settled.GetProperty("replacementOrderId").GetGuid(), retried.GetProperty("replacementOrderId").GetGuid());
                using var scope = e.Scope();
                var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
                var returnId = sold.ReturnIdOf(settled);
                Assert.Single(await db.DebtTransactions.AsNoTracking().Where(t => t.SalesReturnId == returnId).ToListAsync(token));
                Assert.Equal(4_000_000m - paidAmount - debtReduction,
                    await db.DebtAccounts.Where(a => a.Id == e.AccountId).Select(a => a.CurrentBalance).SingleAsync(token));
                // The returned goods and replacement belong to different products.
                Assert.Equal(999,
                    await db.InventoryLotBalances.Where(b => b.InventoryLotId == e.LotId).Select(b => b.QuantityOnHand).SingleAsync(token));
                Assert.Equal(998, await db.InventoryLotBalances.Where(b => b.InventoryLotId == sold.OriginalLotId).Select(b => b.QuantityOnHand).SingleAsync(token));
                // No money goes back: the unused credit fits the outstanding debt in both cases.
                Assert.False(await db.Refunds.AnyAsync(r => r.SalesReturnId == returnId && r.RefundMethod != RefundMethod.ExchangeCredit, token));
            }
        }
    }

    [CreditDbFact]
    public async Task A_cheaper_replacement_is_exchanged_at_the_door_with_the_cash_signed_for()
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
            Assert.True(created.GetProperty("settlement").GetProperty("oneTrip").GetBoolean());
            Assert.Equal("CASH", created.GetProperty("settlement").GetProperty("originalSettlement").GetString());
            Assert.Equal(-1_000_000m, created.GetProperty("difference").GetDecimal());

            // Approved: the replacement is a confirmed DELIVERY order to the address; nothing is collected separately.
            var approved = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/approve", null, token), token);
            var replacement = approved.GetProperty("replacement");
            Assert.Equal("APPROVED", approved.GetProperty("status").GetString());
            Assert.Equal("DELIVERY", replacement.GetProperty("fulfillmentType").GetString());
            Assert.Equal("CONFIRMED", replacement.GetProperty("orderStatus").GetString());
            Assert.Equal(0m, replacement.GetProperty("remainingToPay").GetDecimal());
            Assert.Equal(1_000_000m, approved.GetProperty("settlement").GetProperty("cashAtDoor").GetDecimal());
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsync($"/api/exchanges/{id}/receive", null, token)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/exchanges/{id}/assign-pickup",
                new { storeMemberId = driverMemberId }, token)).StatusCode);
            var replacementId = replacement.GetProperty("orderId").GetGuid();
            var order = await OkAsync(await owner.GetAsync($"/api/orders/{replacementId}", token), token);
            Assert.Equal("Ấp Thới Thuận", order.GetProperty("deliveryAddress").GetProperty("addressLine").GetString());

            // The delivery note says which old goods to take back, the cash due and who may decide.
            var delivery = await DeliveryAsync(owner, driver, order, driverUserId, token);
            var deliveryId = delivery.GetProperty("id").GetGuid();
            var exchange = delivery.GetProperty("exchange");
            Assert.Equal(1_000_000m, exchange.GetProperty("cashAtDoor").GetDecimal());
            Assert.Equal(2, Assert.Single(exchange.GetProperty("oldItems").EnumerateArray()).GetProperty("quantity").GetInt64());
            var decider = exchange.GetProperty("deciders").EnumerateArray()
                .Single(d => d.GetProperty("userId").GetGuid() == e.User.UserId!.Value).GetProperty("userId").GetGuid();
            var attempt = await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{deliveryId}/attempts", new { }, token), token);
            var allocation = delivery.GetProperty("items")[0].GetProperty("allocations")[0].GetProperty("id").GetGuid();
            object Complete(Guid? decidedBy, bool handedOver, string? signature) => new
            {
                items = new[] { new { allocationId = allocation, deliveredBaseQuantity = 1L } },
                receiverName = "Nguyễn Văn Hùng", proofImageUrl = UploadAsync(driver, token).GetAwaiter().GetResult(),
                cashHandedOver = handedOver, signatureImageUrl = signature, exchangeDecidedBy = decidedBy,
            };
            var url = $"/api/deliveries/{deliveryId}/attempts/{attempt.GetProperty("id").GetGuid()}/complete";
            Assert.Equal(HttpStatusCode.UnprocessableEntity,
                (await driver.PostAsJsonAsync(url, Complete(null, true, await UploadAsync(driver, token)), token)).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await driver.PostAsJsonAsync(url, Complete(decider, true, null), token)).StatusCode);
            var signature = await UploadAsync(driver, token);
            var delivered = await OkAsync(await driver.PostAsJsonAsync(url, Complete(decider, true, signature), token), token);
            Assert.Equal("DELIVERED", delivered.GetProperty("status").GetString());

            // Exchanged at the door: the return is complete, the cash refund signed for, the stock moved once each way.
            var after = await OkAsync(await owner.GetAsync($"/api/exchanges/{id}", token), token);
            Assert.Equal("COMPLETED", after.GetProperty("status").GetString());
            Assert.Equal("COMPLETED", after.GetProperty("return").GetProperty("status").GetString());
            Assert.False(string.IsNullOrEmpty(after.GetProperty("settlement").GetProperty("doorDecidedByName").GetString()));
            using var s = e.Scope();
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var cash = await db.Refunds.AsNoTracking().SingleAsync(f => f.SalesReturnId == sold.ReturnIdOf(after)
                && f.RefundMethod == RefundMethod.Cash, token);
            Assert.Equal((RefundStatus.Completed, 1_000_000m, signature), (cash.Status, cash.Amount, cash.ProofFileUrl));
            // Replacement stock: 1000 received − 1 delivered; original stock: 1000 − 4 sold + 2 restocked.
            Assert.Equal(999, await db.InventoryLotBalances.AsNoTracking().Where(b => b.InventoryLotId == e.LotId)
                .Select(b => b.QuantityOnHand).SingleAsync(token));
            Assert.Equal(998, await db.InventoryLotBalances.Where(b => b.InventoryLotId == sold.OriginalLotId).Select(b => b.QuantityOnHand).SingleAsync(token));
            Assert.Contains(after.GetProperty("history").EnumerateArray(), h => h.GetProperty("action").GetString() == "EXCHANGE_APPROVE"
                && h.GetProperty("actorName").GetString() is { Length: > 0 });
            Assert.All((await OkAsync(await farmer.GetAsync($"/api/me/exchanges/{id}", token), token)).GetProperty("history").EnumerateArray(),
                h => Assert.Equal(JsonValueKind.Null, h.GetProperty("actorName").ValueKind));
        }
    }

    [CreditDbFact]
    public async Task A_bank_transfer_refund_is_recorded_after_the_door_and_keeps_the_bank_details_private()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var (owner, farmer, driver, _, driverUserId) = await ActorsAsync(host, e, token);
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
            var approved = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/approve", null, token), token);
            Assert.Equal(0m, approved.GetProperty("settlement").GetProperty("cashAtDoor").GetDecimal());

            // No cash travels with this delivery; the driver names who decided and hands the goods over.
            var order = await OkAsync(await owner.GetAsync($"/api/orders/{approved.GetProperty("replacement").GetProperty("orderId").GetGuid()}", token), token);
            var delivery = await DeliveryAsync(owner, driver, order, driverUserId, token);
            var deliveryId = delivery.GetProperty("id").GetGuid();
            Assert.Equal(0m, delivery.GetProperty("exchange").GetProperty("cashAtDoor").GetDecimal());
            var attempt = await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{deliveryId}/attempts", new { }, token), token);
            await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{deliveryId}/attempts/{attempt.GetProperty("id").GetGuid()}/complete", new
            {
                items = new[] { new { allocationId = delivery.GetProperty("items")[0].GetProperty("allocations")[0].GetProperty("id").GetGuid(), deliveredBaseQuantity = 1L } },
                receiverName = "Nguyễn Văn Hùng", proofImageUrl = await UploadAsync(driver, token), exchangeDecidedBy = e.User.UserId!.Value,
            }, token), token);

            // Exchanged; the store still owes 1.000.000 đ by transfer and records it with the screenshot and its reference.
            var done = await OkAsync(await owner.GetAsync($"/api/exchanges/{id}", token), token);
            Assert.Equal("COMPLETED", done.GetProperty("status").GetString());
            Assert.Equal(1_000_000m, done.GetProperty("settlement").GetProperty("transferDue").GetDecimal());
            Assert.NotEqual("COMPLETED", done.GetProperty("return").GetProperty("status").GetString());
            Assert.False((await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete-refund",
                new { settlementReference = "FT2612080001" }, token)).IsSuccessStatusCode);
            var screenshot = await UploadAsync(owner, token);
            var settled = await OkAsync(await owner.PostAsJsonAsync($"/api/exchanges/{id}/complete-refund",
                new { refundProofUrl = screenshot }, token), token);
            Assert.Equal("COMPLETED", settled.GetProperty("return").GetProperty("status").GetString());
            Assert.Equal(0m, settled.GetProperty("settlement").GetProperty("transferDue").GetDecimal());

            using var s = e.Scope();
            var db = s.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var transfer = await db.Refunds.AsNoTracking().SingleAsync(f => f.SalesReturnId == sold.ReturnIdOf(settled)
                && f.RefundMethod == RefundMethod.BankTransfer, token);
            Assert.Equal((RefundStatus.Completed, 1_000_000m, screenshot), (transfer.Status, transfer.Amount, transfer.ProofFileUrl));
            // Bank details never reach the audit trail (jsonb values, compared as text; the schema belongs to this test).
            var values = await db.AuditLogs.AsNoTracking().Select(a => new { a.NewValues, a.OldValues }).ToListAsync(token);
            Assert.NotEmpty(values);
            Assert.DoesNotContain(values, v => (v.NewValues ?? "").Contains("0123456789") || (v.OldValues ?? "").Contains("0123456789"));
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
            // Requested in store (3 new bottles for 2 back), then the store exchanges at home after all.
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
            Assert.True(switched.GetProperty("settlement").GetProperty("oneTrip").GetBoolean());

            // Approved: the replacement waits for the difference (3 days), and the method is fixed.
            var approved = await OkAsync(await owner.PostAsync($"/api/exchanges/{id}/approve", null, token), token);
            var replacement = approved.GetProperty("replacement");
            var replacementId = replacement.GetProperty("orderId").GetGuid();
            Assert.Equal("PENDING_CONFIRMATION", replacement.GetProperty("orderStatus").GetString());
            Assert.Equal(1_000_000m, replacement.GetProperty("remainingToPay").GetDecimal());
            Assert.NotEqual(JsonValueKind.Null, approved.GetProperty("settlement").GetProperty("paymentDueAt").ValueKind);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/exchanges/{id}/method",
                new { method = "IN_STORE" }, token)).StatusCode);
            // The Farmer sees the same amount left to pay on the order (what payOS would charge) and is notified.
            var payments = await OkAsync(await farmer.GetAsync($"/api/me/orders/{replacementId}/payments", token), token);
            Assert.Equal(1_000_000m, payments.GetProperty("remainingToPay").GetDecimal());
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
                new { evidenceImageUrl = await ReturnEvidenceFixture.UploadAsync(farmer, token), orderId = sold.OrderId, reasonSummary = "Chai bị móp", items = new[] { line }, collectionMethod = "STAFF_PICKUP",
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
            // The replacement remains in ordinary order history, but never in return/exchange pickers.
            var allOrders = await OkAsync(await owner.GetAsync("/api/orders?status=COMPLETED&pageSize=100", token), token);
            Assert.Contains(allOrders.GetProperty("items").EnumerateArray(), o => o.GetProperty("id").GetGuid() == replacementId);
            var pickerOrders = await OkAsync(await owner.GetAsync("/api/orders?status=COMPLETED&pageSize=100&excludeExchangeReplacements=true", token), token);
            Assert.DoesNotContain(pickerOrders.GetProperty("items").EnumerateArray(), o => o.GetProperty("id").GetGuid() == replacementId);
            Assert.Contains(pickerOrders.GetProperty("items").EnumerateArray(), o => o.GetProperty("id").GetGuid() == sold.OrderId);
            Assert.Equal(allOrders.GetProperty("totalCount").GetInt64() - 1, pickerOrders.GetProperty("totalCount").GetInt64());
            foreach (var (actor, prefix) in new[] { (farmer, "/api/me"), (owner, "/api") })
            {
                var rejectedExchange = await actor.PostAsJsonAsync(prefix + "/exchanges", sold.Request(1, new { orderId = replacementId }), token);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, rejectedExchange.StatusCode);
                Assert.Contains("Mỗi đơn chỉ được đổi hàng một lần", await rejectedExchange.Content.ReadAsStringAsync(token));
                var rejectedReturn = await actor.PostAsJsonAsync(prefix + "/returns", sold.Request(1, new {
                    orderId = replacementId, collectionMethod = "STAFF_PICKUP",
                    pickupAddress = new { recipientName = "Khách kiểm thử", recipientPhone = "0912345678", addressLine = "Ấp 3", province = "Cần Thơ" }
                }), token);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, rejectedReturn.StatusCode);
                Assert.Contains("Mỗi đơn chỉ được đổi hàng một lần", await rejectedReturn.Content.ReadAsStringAsync(token));
            }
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

    private sealed record Sold(Guid OrderId, Guid OriginalProductId, Guid OriginalPackagingId, Guid OriginalLotId, Func<long, object, object> Request)
    {
        public Guid ReturnIdOf(JsonElement exchange) => exchange.GetProperty("return").GetProperty("id").GetGuid();
    }

    // 4 bottles at 1.000.000 đ, optionally part-paid in cash, then handed over; the request returns 2 for `newBottles`.
    private static async Task<Sold> SoldAndPaidAsync(HttpClient farmer, HttpClient owner, CreditTestDatabase e, CancellationToken token,
        decimal paidAmount = 4_000_000m)
    {
        var original = await AddProductAsync(e, "ORIGINAL", token);
        await OkAsync(await farmer.PostAsJsonAsync("/api/me/cart/items",
            new { storeProductId = original.StoreProductId, productPackagingId = original.PackagingId, quantity = 4L }, token), token);
        var order = await OkAsync(await farmer.PostAsJsonAsync("/api/me/orders",
            new
            {
                source = "FARMER_MOBILE", settlementType = paidAmount == 4_000_000m ? "FULL_PAYMENT" : "CREDIT", fulfillmentType = "PICKUP",
                creditPlan = paidAmount == 4_000_000m ? null : await EndOfMonthPlanAsync(farmer, null, token),
            }, token), token);
        var orderId = order.GetProperty("id").GetGuid();
        if (paidAmount > 0)
            await OkAsync(await owner.PostAsJsonAsync("/api/payments/cash",
                new { paymentContext = "ORDER_PAYMENT", amount = paidAmount, orderId }, token), token);
        var confirmed = await OkAsync(await owner.PostAsync($"/api/orders/{orderId}/confirm", null, token), token);
        var orderItemId = confirmed.GetProperty("items")[0].GetProperty("id").GetGuid();
        await OkAsync(await owner.PostAsJsonAsync($"/api/orders/{orderId}/pickup", new
        {
            items = new[] { new { orderItemId, lots = new[] { new { inventoryLotId = original.LotId, baseQuantity = 4L } } } },
        }, token), token);
        var exchangeable = await OkAsync(await farmer.GetAsync($"/api/me/orders/{orderId}/exchangeable", token), token);
        var source = exchangeable.GetProperty("items")[0].GetProperty("sources")[0].GetProperty("originalStockMovementItemId").GetGuid();
        var evidence = await ReturnEvidenceFixture.UploadAsync(farmer, token);
        return new Sold(orderId, original.StoreProductId, original.PackagingId, original.LotId, (newBottles, extra) =>
        {
            var body = new Dictionary<string, object?>
            {
                ["orderId"] = orderId,
                ["requestKey"] = Guid.NewGuid(),
                ["reason"] = "Chai bị móp",
                ["evidenceImageUrl"] = evidence,
                ["items"] = new[] { new { orderItemId, returnedBaseQuantity = 2L, reasonCode = "DAMAGED_PRODUCT", originalStockMovementItemId = source } },
                ["replacements"] = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = newBottles } },
            };
            foreach (var p in extra.GetType().GetProperties()) body[p.Name] = p.GetValue(extra);
            return body;
        });
    }

    private sealed record TestProduct(Guid StoreProductId, Guid PackagingId, Guid LotId);
    private static async Task<TestProduct> AddProductAsync(CreditTestDatabase e, string sku, CancellationToken token)
    {
        using var scope = e.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var existing = await db.StoreProducts.Include(p => p.Product).SingleAsync(p => p.Id == e.StoreProductId, token);
        var unit = await db.ProductPackagings.Where(p => p.Id == e.PackagingId).Select(p => p.UnitId).SingleAsync(token);
        var priceList = await db.PriceListItems.Where(p => p.StoreProductId == e.StoreProductId).Select(p => p.PriceListId).FirstAsync(token);
        var product = new Product(existing.Product.CategoryId, sku, sku);
        var pack = product.AddPackaging(unit, 1, true, true, true, "ACTIVE", "Bottle");
        var storeProduct = new StoreProduct(e.StoreId, product.Id);
        var lot = new InventoryLot(storeProduct.Id, sku + "-LOT", null, new DateOnly(2027, 12, 31));
        lot.ReceiveStock(1000, 100_000);
        db.AddRange(product, storeProduct, lot, new PriceListItem(priceList, storeProduct, pack, 1_000_000m));
        await db.SaveChangesAsync(token);
        return new(storeProduct.Id, pack.Id, lot.Id);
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
