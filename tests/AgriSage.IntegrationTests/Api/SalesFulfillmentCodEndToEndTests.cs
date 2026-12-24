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

// Real HTTP/JWT/permissions, PostgreSQL, ledgers and row locks. Isolated schemas on an explicit dedicated database.
public sealed class SalesFulfillmentCodEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact] public Task Cash_pickup_atomic_checkout_and_replay() => FlowAsync("FULL_PAYMENT", false);
    [CreditDbFact] public Task Credit_pickup_posts_debt_once() => FlowAsync("CREDIT", false);
    [CreditDbFact] public Task Prepaid_delivery_issues_on_handover_only_once() => FlowAsync("FULL_PAYMENT", true);
    [CreditDbFact] public Task Cod_delivery_payment_and_cash_remittance_are_separate() => FlowAsync("COD", true);
    [CreditDbFact] public Task Credit_delivery_converts_reservation_only_after_actual_delivery() => FlowAsync("CREDIT", true);
    [CreditDbFact] public Task Cod_short_collection_does_not_complete_or_become_credit() => FlowAsync("COD", true, shortCash: true);
    [CreditDbFact] public Task Payos_checkout_requires_verified_backend_payment() => FlowAsync("FULL_PAYMENT", true, gateway: true);
    [CreditDbFact] public Task Verified_payment_survives_stock_confirmation_failure_and_recovers_without_recharge() => FlowAsync("FULL_PAYMENT", true, gateway: true, recoverStock: true);
    [CreditDbFact] public Task Failed_delivery_returns_stock_only_after_physical_receipt() => FlowAsync("COD", true, failed: true);

    [CreditDbFact] public Task Cod_partial_attempt_retry_issues_once_and_collects_only_delivered_value() => FlowAsync("COD", true, partial: true);
    // A credit order with a plan is received once (2026-12-15) and every credit order has a plan (2026-12-18): a partial credit
    // delivery cancels the rest instead of retrying it (AlternatePathsEndToEndTests); COD keeps the partial retry above.
    [CreditDbFact] public Task Cod_second_trip_can_be_planned_while_first_is_on_road() => FlowAsync("COD", true, splitNotes: true);
    [CreditDbFact] public Task Cod_cash_stays_with_its_trip_when_second_trip_finishes_first() => FlowAsync("COD", true, splitNotes: true, reverseNotes: true);
    [CreditDbFact] public Task Cod_cash_custody_survives_partial_delivery_and_physical_return() => FlowAsync("COD", true, partial: true, returnPartial: true);

    // One note only: a credit order with a plan goes out in a single note.
    [CreditDbFact] public Task Credit_cancellation_after_return_releases_shared_reservation() => FlowAsync("CREDIT", true, failed: true);
    [CreditDbFact] public Task Historical_dispatched_note_keeps_completion_time_posting() => FlowAsync("CREDIT", true, legacy: true);

    [CreditDbFact] public Task Selected_physical_lots_and_assignment_are_atomic() => FlowAsync("FULL_PAYMENT", true, selectedLots: true);
    [CreditDbFact] public Task Cod_bank_payment_is_verified_directly_by_store() => FlowAsync("COD", true, codTransfer: true);

    private async Task FlowAsync(string settlement, bool deliver, bool shortCash = false, bool gateway = false, bool failed = false, bool partial = false, bool splitNotes = false, bool legacy = false, bool selectedLots = false, bool codTransfer = false, bool reverseNotes = false, bool returnPartial = false, bool recoverStock = false)
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var driverId = await host.AddMemberAsync(RoleCode.DeliveryStaff, "DELIVERY_STAFF", "COD Driver", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var driver = await host.ClientAsync(driverId, "DELIVERY_STAFF", token);
        if (shortCash)
        {
            // A COD shortage must not be added to an existing customer receivable.
            await OkAsync(await owner.PostAsJsonAsync($"/api/customers/{e.FarmerId}/debt/manual-entries",
                new { amount = 350_000, dueDate = "2026-12-01", reason = "Opening balance", incurredOn = "2020-01-01", expectedBalance = 0 }, token), token);
        }
        var key = Guid.NewGuid();
        var creditPlan = settlement == "CREDIT" ? await EndOfMonthPlanAsync(owner, e.FarmerId, token) : null;
        var request = new
        {
            operationKey = key,
            order = new
            {
                customerType = "REGISTERED", farmerProfileId = e.FarmerId, settlementType = settlement,
                fulfillmentType = deliver ? "DELIVERY" : "PICKUP",
                deliveryAddress = deliver ? new { recipientName = "Farmer Test", recipientPhone = "0912345678", addressLine = "Ap 3", province = "Can Tho" } : null,
                items = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 2 } },
                creditPlan,
            },
            collectCash = settlement == "FULL_PAYMENT" && !gateway, handOver = !deliver, defer = gateway,
        };
        var order = await OkAsync(await owner.PostAsJsonAsync("/api/counter-sales/checkout", request, token), token);
        var orderId = order.GetProperty("id").GetGuid();
        var replay = await OkAsync(await owner.PostAsJsonAsync("/api/counter-sales/checkout", request, token), token);
        Assert.Equal(orderId, replay.GetProperty("id").GetGuid());
        if (gateway)
        {
            var refused = await owner.PostAsJsonAsync($"/api/counter-sales/{orderId}/finish", new { }, token);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            var payment = await OkAsync(await owner.PostAsJsonAsync("/api/payments/payos", new { paymentContext = "ORDER_PAYMENT", orderId }, token), token);
            if (recoverStock)
            {
                using var scope = e.Scope(); var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
                var lot = await db.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == e.LotId, token);
                lot.IssueUnreserved(1000); // Another sale exhausted the stock while the gateway link was open.
                await db.SaveChangesAsync(token);
            }
            await OkAsync(await owner.PostAsync($"/api/payments/{payment.GetProperty("paymentId").GetGuid()}/simulate-paid", null, token), token);
            if (recoverStock)
            {
                var pending = await OkAsync(await owner.GetAsync($"/api/orders/{orderId}", token), token);
                Assert.Equal("PENDING_CONFIRMATION", pending.GetProperty("status").GetString());
                using var scope = e.Scope(); var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
                Assert.Equal(1, await db.Payments.CountAsync(p => p.OrderId == orderId && p.Status == AgriSage.Domain.Features.Payments.Enums.PaymentStatus.Paid, token));
                Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.EntityId == orderId && a.Action == "ORDER_CONFIRMATION_RETRY_REQUIRED", token));
                var lot = await db.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == e.LotId, token);
                lot.ReceiveStock(1000, 100_000);
                await db.SaveChangesAsync(token);
                await scope.ServiceProvider.GetRequiredService<AgriSage.Application.Features.Orders.PaidOrderRecovery>().TryConfirmAsync(orderId, token);
            }
            var autoConfirmed = await OkAsync(await owner.GetAsync($"/api/orders/{orderId}", token), token);
            Assert.Equal("PREPARING", autoConfirmed.GetProperty("status").GetString());
            order = await OkAsync(await owner.PostAsJsonAsync($"/api/counter-sales/{orderId}/finish", new { }, token), token);
        }
        if (!deliver)
        {
            Assert.Equal("COMPLETED", order.GetProperty("status").GetString());
            await AssertLedgerAsync(e, orderId, settlement, 998, 1, settlement == "CREDIT" ? 2_000_000 : 0, token);
            return;
        }
        Assert.Equal("PREPARING", order.GetProperty("status").GetString());
        async Task RevenueAsync(decimal expected)
        {
            var day = AgriSage.Application.Common.BusinessCalendar.Today(host.Clock.UtcNow).ToString("yyyy-MM-dd");
            var report = await OkAsync(await owner.GetAsync($"/api/reports/revenue-summary?fromDate={day}&toDate={day}", token), token);
            Assert.Equal(expected, report.GetProperty("current").GetProperty("fulfilledValue").GetDecimal());
            var sales = await OkAsync(await owner.GetAsync($"/api/reports/sales?fromDate={day}&toDate={day}", token), token);
            Assert.Equal(expected, sales.GetProperty("totals").GetProperty("fulfilledValue").GetDecimal());
        }
        await RevenueAsync(0);
        var itemId = order.GetProperty("items")[0].GetProperty("id").GetGuid();
        var noteRequest = new { orderId, items = new[] { new { orderItemId = itemId, plannedQuantity = splitNotes ? 1 : 2, lots = selectedLots ? new[] { new { inventoryLotId = e.LotId, baseQuantity = 2 } } : null } },
            assignedToUserId = driverId, operationKey = Guid.NewGuid(), scheduledAt = DateTimeOffset.UtcNow.AddDays(1), note = "Call first" };
        if (selectedLots)
        {
            var invalidDriver = await owner.PostAsJsonAsync("/api/deliveries", new { orderId, items = noteRequest.items,
                assignedToUserId = e.User.UserId, operationKey = noteRequest.operationKey }, token);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidDriver.StatusCode);
            using var validationScope = e.Scope();
            Assert.Equal(0, await validationScope.ServiceProvider.GetRequiredService<AgriSageDbContext>().Deliveries.CountAsync(token));
        }
        var note = await OkAsync(await owner.PostAsJsonAsync("/api/deliveries", noteRequest, token), token);
        var deliveryId = note.GetProperty("id").GetGuid();
        Assert.Equal("ASSIGNED", note.GetProperty("status").GetString());
        Assert.Equal(1_000_000, note.GetProperty("items")[0].GetProperty("unitPrice").GetDecimal());
        Assert.Equal(deliveryId, (await OkAsync(await owner.PostAsJsonAsync("/api/deliveries", noteRequest, token), token)).GetProperty("id").GetGuid());
        await AssertLedgerAsync(e, orderId, settlement, 1000, 0, 0, token);
        if (legacy)
        {
            using var scope = e.Scope(); var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var old = await db.Deliveries.SingleAsync(d => d.Id == deliveryId, token);
            // Simulates a historical dispatched row that predates the issue marker; its stock remains reserved.
            db.Entry(old).Property(d => d.Status).CurrentValue = AgriSage.Domain.Features.Deliveries.Enums.DeliveryStatus.OutForDelivery;
            db.Entry(old).Property(d => d.DispatchedAt).CurrentValue = host.Clock.UtcNow;
            await db.SaveChangesAsync(token);
        }
        note = await OkAsync(await owner.PostAsync($"/api/deliveries/{deliveryId}/dispatch", null, token), token);
        Assert.Equal("OUT_FOR_DELIVERY", note.GetProperty("status").GetString());
        Assert.Equal(legacy ? JsonValueKind.Null : JsonValueKind.String, note.GetProperty("issueStockMovementId").ValueKind);
        await AssertLedgerAsync(e, orderId, settlement, legacy ? 1000 : splitNotes ? 999 : 998, legacy ? 0 : 1, 0, token);
        await RevenueAsync(0);
        await OkAsync(await owner.PostAsync($"/api/deliveries/{deliveryId}/dispatch", null, token), token);
        JsonElement secondNote = default;
        if (splitNotes)
        {
            secondNote = await OkAsync(await owner.PostAsJsonAsync("/api/deliveries", new { orderId,
                items = new[] { new { orderItemId = itemId, plannedQuantity = 1 } }, assignedToUserId = driverId,
                operationKey = Guid.NewGuid() }, token), token);
        }
        if (reverseNotes)
        {
            var firstNote = note;
            deliveryId = secondNote.GetProperty("id").GetGuid();
            note = await OkAsync(await owner.PostAsync($"/api/deliveries/{deliveryId}/dispatch", null, token), token);
            secondNote = firstNote;
        }

        // Dispatch hands the goods over but never starts the trip: the driver starts it. A repeated start (lost
        // response) returns the running attempt rather than creating a second one.
        Assert.Equal(0, note.GetProperty("attempts").GetArrayLength());
        var started = await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{deliveryId}/attempts", new { }, token), token);
        var attemptId = started.GetProperty("id").GetGuid();
        var startedAgain = await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{deliveryId}/attempts", new { }, token), token);
        Assert.Equal(attemptId, startedAgain.GetProperty("id").GetGuid());
        var allocations = note.GetProperty("items")[0].GetProperty("allocations").EnumerateArray().Where(a => a.GetProperty("status").GetString() is not ("RELEASED" or "CANCELLED")).ToArray();
        if (codTransfer)
        {
            var transfer = await OkAsync(await driver.PostAsync($"/api/deliveries/{deliveryId}/cod-payment", null, token), token);
            Assert.Equal(2_000_000, transfer.GetProperty("amount").GetDecimal());
            await OkAsync(await owner.PostAsync($"/api/payments/{transfer.GetProperty("paymentId").GetGuid()}/simulate-paid", null, token), token);
            var verified = await OkAsync(await driver.GetAsync($"/api/deliveries/{deliveryId}", token), token);
            Assert.Equal(0, verified.GetProperty("payment").GetProperty("amountToCollect").GetDecimal());
        }
        var complete = new
        {
            items = allocations.Select(a => new { allocationId = a.GetProperty("id").GetGuid(), deliveredBaseQuantity = failed ? 0 : partial ? 1 : a.GetProperty("allocatedBaseQuantity").GetInt64() }).ToArray(),
            receiverName = failed ? null : "Farmer Test", proofImageUrl = failed ? null : "https://cdn.example.com/2026/12/0123456789abcdef0123456789abcdef.jpg",
            failureReasonCode = failed || partial ? "CUSTOMER_ABSENT" : null, codCashCollected = settlement == "COD" && !failed && !codTransfer ? shortCash || partial || splitNotes ? 1_000_000 : 2_000_000 : 0,
        };
        await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{deliveryId}/attempts/{attemptId}/complete", complete, token), token);
        await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{deliveryId}/attempts/{attemptId}/complete", complete, token), token);
        if (failed)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { reason = "return" }, token)).StatusCode);
            await AssertLedgerAsync(e, orderId, settlement, legacy ? 1000 : splitNotes ? 999 : 998, legacy ? 0 : 1, 0, token);
            await OkAsync(await owner.PostAsJsonAsync($"/api/deliveries/{deliveryId}/receive-remainder", new { reason = "Received all goods physically", receivedAll = true }, token), token);
            await OkAsync(await owner.PostAsJsonAsync($"/api/deliveries/{deliveryId}/receive-remainder", new { reason = "Received all goods physically", receivedAll = true }, token), token);
            await AssertLedgerAsync(e, orderId, settlement, 1000, 2, 0, token);
            await OkAsync(await owner.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { reason = "Goods received; cancel remainder" }, token), token);
            using var scope = e.Scope(); var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            Assert.Equal(0, await db.InventoryLotBalances.Where(b => b.InventoryLotId == e.LotId).Select(b => b.QuantityReserved).SingleAsync(token));
            Assert.Equal(0, await db.CreditReservations.Where(r => r.OrderId == orderId).SumAsync(r => r.AmountReserved - r.AmountConsumed - r.AmountReleased, token));
            return;
        }
        if (partial || splitNotes)
        {
            await RevenueAsync(1_000_000);
            if (settlement == "COD" && splitNotes)
            {
                var paidTrip = await OkAsync(await driver.GetAsync($"/api/deliveries/{deliveryId}", token), token);
                var unpaidTrip = await OkAsync(await driver.GetAsync($"/api/deliveries/{secondNote.GetProperty("id").GetGuid()}", token), token);
                Assert.Equal(0, paidTrip.GetProperty("payment").GetProperty("amountToCollect").GetDecimal());
                Assert.Equal(1_000_000, unpaidTrip.GetProperty("payment").GetProperty("amountToCollect").GetDecimal());
            }
            var targetId = splitNotes ? secondNote.GetProperty("id").GetGuid() : deliveryId;
            if (returnPartial)
            {
                await OkAsync(await owner.PostAsJsonAsync($"/api/deliveries/{deliveryId}/receive-remainder", new { reason = "Physically received the undelivered bottle", receivedAll = true }, token), token);
                var summary = await OkAsync(await owner.GetAsync("/api/payments/cod/summary", token), token);
                Assert.Equal(1_000_000, summary[0].GetProperty("cashHeld").GetDecimal());
                Assert.Equal(1_000_000, summary[0].GetProperty("amountToCollect").GetDecimal());
                Assert.Equal(0, summary[0].GetProperty("directToStore").GetDecimal());
                var retry = await OkAsync(await owner.PostAsJsonAsync("/api/deliveries", new { orderId,
                    items = new[] { new { orderItemId = itemId, plannedQuantity = 1 } }, assignedToUserId = driverId, operationKey = Guid.NewGuid() }, token), token);
                targetId = retry.GetProperty("id").GetGuid();
            }
            var next = await OkAsync(await owner.PostAsync($"/api/deliveries/{targetId}/dispatch", null, token), token);
            Assert.DoesNotContain(next.GetProperty("attempts").EnumerateArray(), a => a.GetProperty("status").GetString() == "IN_PROGRESS");
            var nextAttempt = (await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{targetId}/attempts", new { }, token), token))
                .GetProperty("id").GetGuid();
            var nextAllocation = next.GetProperty("items")[0].GetProperty("allocations").EnumerateArray().First(a => a.GetProperty("status").GetString() is not ("RELEASED" or "CANCELLED")).GetProperty("id").GetGuid();
            await OkAsync(await driver.PostAsJsonAsync($"/api/deliveries/{targetId}/attempts/{nextAttempt}/complete", new
            {
                items = new[] { new { allocationId = nextAllocation, deliveredBaseQuantity = 1 } },
                receiverName = "Farmer Test", proofImageUrl = "https://cdn.example.com/2026/12/1123456789abcdef0123456789abcdef.jpg",
                codCashCollected = settlement == "COD" ? 1_000_000 : 0,
            }, token), token);
        }
        await RevenueAsync(2_000_000);
        var final = await OkAsync(await owner.GetAsync($"/api/orders/{orderId}", token), token);
        Assert.Equal(shortCash ? "PARTIALLY_FULFILLED" : "COMPLETED", final.GetProperty("status").GetString());
        await AssertLedgerAsync(e, orderId, settlement, 998, returnPartial ? 3 : splitNotes ? 2 : 1, settlement == "CREDIT" ? 2_000_000 : 0, token);
        if (settlement != "COD") return;
        var collections = await OkAsync(await owner.GetAsync("/api/payments/cod", token), token);
        if (codTransfer) { Assert.Equal(0, collections.GetArrayLength()); return; }
        var collectionId = collections[0].GetProperty("id").GetGuid();
        var remit = new { operationKey = Guid.NewGuid(), items = collections.EnumerateArray().Select(c => new { collectionId = c.GetProperty("id").GetGuid(), amount = c.GetProperty("amount").GetDecimal() }).ToArray(), note = "Shift A" };
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.PostAsJsonAsync("/api/payments/cod/remit", remit, token)).StatusCode);
        await OkAsync(await owner.PostAsJsonAsync("/api/payments/cod/remit", remit, token), token);
        await OkAsync(await owner.PostAsJsonAsync("/api/payments/cod/remit", remit, token), token);
        using var custodyScope = e.Scope(); var custodyDb = custodyScope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(partial || splitNotes ? 2 : 1, await custodyDb.CodRemittances.CountAsync(token));
        Assert.Equal(partial || splitNotes ? 2 : 1, await custodyDb.Payments.CountAsync(p => p.OrderId == orderId, token));
        Assert.Equal(0, await custodyDb.DebtEntries.CountAsync(d => d.OrderId == orderId, token));
        if (shortCash)
        {
            async Task AssertExistingDebtAsync()
            {
                Assert.Equal(350_000m, await custodyDb.DebtAccounts.Where(a => a.FarmerProfileId == e.FarmerId)
                    .Select(a => a.CurrentBalance).SingleAsync(token));
                Assert.Equal(1, await custodyDb.DebtTransactions.CountAsync(token));
            }
            await AssertExistingDebtAsync();
            Assert.Equal(1, await custodyDb.DeliveryIncidents.CountAsync(i => i.DeliveryId == deliveryId, token));
            await OkAsync(await owner.PostAsJsonAsync("/api/payments/cash", new { paymentContext = "ORDER_PAYMENT", orderId, amount = 1_000_000 }, token), token);
            var recovered = await OkAsync(await owner.GetAsync($"/api/orders/{orderId}", token), token);
            Assert.Equal("COMPLETED", recovered.GetProperty("status").GetString());
            var money = await OkAsync(await owner.GetAsync($"/api/orders/{orderId}/payments", token), token);
            Assert.Equal(0, money.GetProperty("availablePrepayment").GetDecimal());
            await AssertExistingDebtAsync();
        }
    }

    private static async Task AssertLedgerAsync(CreditTestDatabase e, Guid orderId, string settlement, long onHand, int movements, decimal debt, CancellationToken token)
    {
        using var scope = e.Scope(); var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(onHand, await db.InventoryLotBalances.Where(b => b.InventoryLotId == e.LotId).Select(b => b.QuantityOnHand).SingleAsync(token));
        Assert.Equal(movements, await db.StockMovements.CountAsync(m => m.OrderId == orderId, token));
        Assert.Equal(debt, await db.DebtEntries.Where(d => d.OrderId == orderId).SumAsync(d => d.OriginalAmount, token));
        if (settlement == "COD") Assert.Equal(0, await db.CreditReservations.CountAsync(r => r.OrderId == orderId, token));
    }
}
