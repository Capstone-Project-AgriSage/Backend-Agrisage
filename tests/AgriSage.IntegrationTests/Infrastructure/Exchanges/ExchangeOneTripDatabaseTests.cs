using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Deliveries;
using AgriSage.Application.Features.Exchanges;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Payments;
using AgriSage.Application.Features.Permissions;
using AgriSage.Application.Features.Pricing;
using AgriSage.Application.Features.Returns;
using AgriSage.Domain.Features.Credit.Entities;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Deliveries.Enums;
using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Payments.Enums;
using AgriSage.Domain.Features.Pricing.Entities;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Payments;
using AgriSage.IntegrationTests.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AgriSage.IntegrationTests.Infrastructure.Exchanges;

// One-trip exchange at home and settlement by the original payment (EXCHANGES.md, 2026-12-07). Applies all reviewed
// migrations in a transaction-local schema; the schema and every fixture roll back.
public class ExchangeOneTripDatabaseTests(ITestOutputHelper output)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string Proof = "https://cdn.example.com/2026/12/0123456789abcdef0123456789abcdef.jpg";
    private const string Signature = "https://cdn.example.com/2026/12/fedcba9876543210fedcba9876543210.jpg";

    private sealed class Clock : IDateTimeProvider
    {
        public TimeSpan Offset { get; set; }
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow + Offset;
    }

    private sealed record Env(ExchangeService Exchanges, DeliveryService Deliveries, DeliveryAttemptService Attempts,
        ExchangePaymentExpiryService Expiry, DeliveryPreparationService Preparation);

    private static Env Build(AgriSageDbContext db, RealDb.MutableUser user, Clock clock)
    {
        var locks = new RowLockService(db); var audit = new AuditTrail(db, user, clock);
        var sources = new ReturnSources(db); var queries = new SalesReturnQueries(db, sources, clock);
        var permissions = new PermissionEvaluator(db, user);
        var returns = new SalesReturnService(db, locks, user, clock, audit, queries, sources, new DebtReturnPosting(db, locks, clock, audit), permissions);
        var ledger = new OrderPrepaymentLedger(db); var eligibility = new CreditEligibilityService(db, clock);
        var guard = new OrderSettlementGuard(db, locks, ledger, eligibility, clock);
        var paymentCancellation = new OrderPaymentCancellation(db, locks, new FakePaymentGateway(), clock, audit);
        var proofs = new DeliveryProofUrls(new AgriSage.IntegrationTests.Api.FilesHttpTests.FakeStorage());
        var posting = new FulfillmentPostingService(db, locks, new FulfillmentFinancialPosting(db, locks, ledger, audit), paymentCancellation);
        var oneTrip = new ExchangeOneTrip(db, locks, clock, audit, queries, returns,
            new OrderCanceller(db, locks, guard, paymentCancellation), proofs);
        var exchanges = new ExchangeService(db, locks, user, clock, audit, queries, returns,
            new OrderBuilder(db, new PriceResolver(db), user, clock, audit, eligibility),
            new OrderConfirmer(db, locks, guard, user, clock, audit), posting,
            new PaymentAllocator(clock, new CreditReservationAdjuster(db, locks, clock), new DebtRepaymentPosting(db, locks, clock)),
            permissions, proofs, ledger, eligibility, oneTrip);
        var access = new DeliveryAccess(db, user); var deliveryQueries = new DeliveryQueries(db);
        var deliveries = new DeliveryService(db, access, deliveryQueries, locks, clock,
            new AgriSage.Infrastructure.Persistence.NpgsqlErrorClassifier(), audit, ledger, posting);
        var attempts = new DeliveryAttemptService(db, access, deliveryQueries, proofs, posting, locks, clock, audit,
            new ExchangeCashHandover(db, locks, audit, proofs), oneTrip);
        return new(exchanges, deliveries, attempts, new ExchangePaymentExpiryService(db, locks, oneTrip, clock, audit),
            new(db, access, locks, clock, audit, deliveryQueries, null, oneTrip));
    }

    [RealDbFact]
    public async Task One_trip_exchange_settles_by_the_original_payment_at_the_door()
    {
        await using var session = await RealDb.Session.StartAsync();
        await using var setup = session.NewContext();
        var schema = "exchange_one_trip_" + Guid.NewGuid().ToString("N");
        await setup.Database.ExecuteSqlRawAsync("CREATE SCHEMA " + schema + "; SET LOCAL search_path TO " + schema + ";", Token);
        await setup.Database.ExecuteSqlRawAsync(setup.GetService<IMigrator>().GenerateScript(null, null, MigrationsSqlGenerationOptions.NoTransactions), Token);
        var (customer, store, farmer) = await session.SeedAsync(setup);
        var adminRole = new Role(RoleCode.Admin, "Admin"); var admin = new User(adminRole.Id, "Exchange admin", "hash", "one-trip-admin@example.test", null);
        var ownerRole = new Role(RoleCode.StoreOwner, "Owner"); var owner = new User(ownerRole.Id, "Chủ cửa hàng", "hash", "one-trip-owner@example.test", null);
        var driverRole = new Role(RoleCode.DeliveryStaff, "Delivery"); var driver = new User(driverRole.Id, "Tài xế", "hash", "one-trip-driver@example.test", null);
        setup.AddRange(adminRole, admin, ownerRole, owner, driverRole, driver,
            new StoreMember(store.Id, owner.Id), new StoreMember(store.Id, driver.Id));
        foreach (var definition in PermissionCatalog.Entries.Where(d => d.DefaultRoles.Contains("STORE_OWNER")))
            setup.RolePermissions.Add(new RolePermission(ownerRole.Id, definition.Id, true));
        var prices = new PriceList(store.Id, "OT-PRICE", "One trip price", DateTimeOffset.UtcNow.AddDays(-1), isWalkInDefault: true); prices.Activate();
        var category = new Category("OT", "One trip"); var unit = new Unit("BAG", "Bag");
        var tier = new CreditTier(store.Id, "OT-TIER", "Tier", 1_000_000m, 30);
        var account = new DebtAccount(store.Id, farmer.Id);
        setup.AddRange(prices, category, unit, tier, account,
            new FarmerCreditProfile(store.Id, farmer.Id, 1_000_000m, admin.Id, DateTimeOffset.UtcNow, tier.Id));
        await setup.SaveChangesAsync(Token);

        var clock = new Clock();
        async Task<T> As<T>(User who, string role, Func<Env, Task<T>> call)
        {
            session.CurrentUser.UserId = who.Id; session.CurrentUser.Role = role;
            await using var db = session.NewContext();
            return await call(Build(db, session.CurrentUser, clock));
        }
        Task<T> Admin<T>(Func<Env, Task<T>> call) => As(admin, "ADMIN", call);
        var address = new DeliveryAddressRequest("Nông dân", "0912345678", "1 Đường Ruộng", "Đồng Tháp");

        // An original order of 2 bags at 100 (return value 200), paid by `paidBy` (null = CREDIT with 200 unpaid), and a
        // replacement product priced `newPrice`.
        var scenario = 0;
        async Task<(Order Order, CreateExchangeRequest Request, InventoryLot OldLot, InventoryLot NewLot)> Original(PaymentMethod? paidBy, decimal newPrice,
            AgriSage.Domain.Features.Debt.CreditTerms? terms = null)
        {
            scenario++;
            var oldProduct = new Product(category.Id, "OT-OLD-" + scenario, "Old " + scenario);
            var oldPack = oldProduct.AddPackaging(unit.Id, 1, true, true, true, "ACTIVE");
            var oldSp = new StoreProduct(store.Id, oldProduct.Id); var oldLot = new InventoryLot(oldSp.Id, "OT-OLD-" + scenario);
            var newProduct = new Product(category.Id, "OT-NEW-" + scenario, "New " + scenario);
            var newPack = newProduct.AddPackaging(unit.Id, 1, true, true, true, "ACTIVE");
            var newSp = new StoreProduct(store.Id, newProduct.Id); var newLot = new InventoryLot(newSp.Id, "OT-NEW-" + scenario);
            var credit = paidBy is null;
            var order = new Order(store.Id, "OD-OT-" + scenario, OrderSource.Counter, CustomerType.Registered, admin.Id, "Customer",
                credit ? SettlementType.Credit : SettlementType.FullPayment, FulfillmentType.Pickup, farmer.Id);
            var item = order.AddItem(oldSp, oldPack, oldProduct.Sku, oldProduct.Name, "Bag", 2, 100m);
            if (terms is not null) order.AcceptCreditTerms(terms, admin.Id, DateTimeOffset.UtcNow);
            order.Confirm(admin.Id, DateTimeOffset.UtcNow, credit ? 30 : null);
            var stockIn = new StockMovement(store.Id, "SM-OT-IN-" + scenario, StockMovementType.StockIn, DateTimeOffset.UtcNow, admin.Id);
            stockIn.AddItem(oldLot.Id, oldLot.ReceiveStock(100, 10m)); stockIn.AddItem(newLot.Id, newLot.ReceiveStock(10, 20m)); stockIn.Post(admin.Id, DateTimeOffset.UtcNow);
            var sale = new StockMovement(store.Id, "SM-OT-SALE-" + scenario, StockMovementType.Sale, DateTimeOffset.UtcNow, admin.Id, orderId: order.Id);
            var saleLine = sale.AddItem(oldLot.Id, oldLot.IssueUnreserved(2)); sale.Post(admin.Id, DateTimeOffset.UtcNow);
            order.RecordFulfillment(item.Id, 2, admin.Id, DateTimeOffset.UtcNow);
            setup.AddRange(oldProduct, oldSp, oldLot, newProduct, newSp, newLot, order, stockIn, sale, new PriceListItem(prices.Id, newSp, newPack, newPrice));
            if (paidBy is { } method)
            {
                var paid = new Payment(store.Id, "PM-OT-" + scenario, PaymentContext.OrderPayment, method, 200m, DateTimeOffset.UtcNow, farmer.Id, admin.Id, orderId: order.Id);
                if (method == PaymentMethod.PayOs) paid.MarkPaid(PaymentConfirmationSource.PayOsWebhook, DateTimeOffset.UtcNow, null, "TX-OT-" + scenario);
                else paid.MarkPaid(PaymentConfirmationSource.Staff, DateTimeOffset.UtcNow, admin.Id);
                var allocation = paid.AllocateToOrder(order.Id, 200m, DateTimeOffset.UtcNow, admin.Id); paid.ConsumePrepayment(allocation.Id, 200m);
                setup.Add(paid);
            }
            else
            {
                await setup.Entry(account).ReloadAsync(Token); // other contexts post to it between scenarios
                var entry = account.CreateCreditSaleEntry("DE-OT-" + scenario, DebtEntrySourceType.Pickup, order.Id, sale.Id, 200m, 0m,
                    DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), admin.Id, DateTimeOffset.UtcNow);
                setup.AddRange(entry.Entry, entry.Transaction);
            }
            await setup.SaveChangesAsync(Token);
            var request = new CreateExchangeRequest(order.Id, Guid.NewGuid(), "Đổi sang loại khác",
                [new(item.Id, 2, "OTHER", OriginalStockMovementItemId: saleLine.Id)], [new(newSp.Id, newPack.Id, 1)],
                Method: "AT_HOME", PickupAddress: address);
            return (order, request, oldLot, newLot);
        }

        // Staff create the delivery note of the replacement, assign the driver and dispatch; the driver starts the attempt.
        async Task<(Guid Delivery, Guid Attempt, Guid Allocation, long Quantity)> Dispatch(Guid replacementId)
        {
            Guid itemId; await using (var read = session.NewContext())
                itemId = await read.OrderItems.Where(i => i.OrderId == replacementId).Select(i => i.Id).SingleAsync(Token);
            var delivery = await Admin(e => e.Deliveries.CreateAsync(new(replacementId, [new(itemId, 1)]), Token));
            await Admin(e => e.Deliveries.AssignAsync(delivery.Id, new(driver.Id), Token));
            await Admin(e => e.Deliveries.DispatchAsync(delivery.Id, Token));
            var attempt = await As(driver, "DELIVERY_STAFF", e => e.Attempts.StartAsync(delivery.Id, new(), Token));
            var allocation = delivery.Items.Single().Allocations.Single();
            return (delivery.Id, attempt.Id, allocation.Id, allocation.AllocatedBaseQuantity);
        }

        // A. Cash original, new goods cheaper (150 for 200): confirmed at approval; the driver hands 50 cash back.
        var a = await Original(PaymentMethod.Cash, 150m);
        var created = await Admin(e => e.Exchanges.CreateAsync(a.Request, false, Token));
        Assert.True(created.Settlement!.OneTrip); Assert.Equal("CASH", created.Settlement.OriginalSettlement);
        Assert.Equal(-50m, created.Difference); Assert.Equal(50m, created.Settlement.CashAtDoor);
        var approved = await Admin(e => e.Exchanges.ApproveAsync(created.Id, Token));
        Assert.Equal("CONFIRMED", approved.Replacement!.OrderStatus); Assert.Null(approved.Settlement!.PaymentDueAt);
        await Assert.ThrowsAsync<AgriSage.Domain.Common.Exceptions.DomainException>(() => Admin(e => e.Exchanges.ReceiveAsync(created.Id, Token)));
        var trip = await Dispatch(approved.ReplacementOrderId!.Value);
        var view = await As(driver, "DELIVERY_STAFF", e => e.Deliveries.GetAsync(trip.Delivery, Token));
        Assert.Equal(50m, view.Exchange!.CashAtDoor); Assert.Contains(view.Exchange.Deciders, d => d.UserId == owner.Id);
        var done = new CompleteAttemptRequest([new(trip.Allocation, trip.Quantity)], "Nông dân", Proof);
        await Assert.ThrowsAsync<BusinessRuleException>(() => As(driver, "DELIVERY_STAFF", e => e.Attempts.CompleteAsync(trip.Delivery, trip.Attempt, done, Token)));
        await Assert.ThrowsAsync<BusinessRuleException>(() => As(driver, "DELIVERY_STAFF", e => e.Attempts.CompleteAsync(trip.Delivery, trip.Attempt,
            done with { ExchangeDecidedBy = owner.Id }, Token)));
        await As(driver, "DELIVERY_STAFF", e => e.Attempts.CompleteAsync(trip.Delivery, trip.Attempt,
            done with { ExchangeDecidedBy = owner.Id, CashHandedOver = true, SignatureImageUrl = Signature }, Token));
        var settled = await Admin(e => e.Exchanges.GetAsync(created.Id, false, Token));
        Assert.Equal("COMPLETED", settled.Status); Assert.Equal("COMPLETED", settled.Return.Status);
        Assert.Equal("Chủ cửa hàng", settled.Settlement!.DoorDecidedByName); Assert.Equal("COMPLETED", settled.Replacement!.OrderStatus);
        await using (var check = session.NewContext())
        {
            Assert.Equal(100, (await check.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == a.OldLot.Id, Token)).Balance.QuantityOnHand);
            Assert.Equal(9, (await check.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == a.NewLot.Id, Token)).Balance.QuantityOnHand);
            var refunds = await check.Refunds.Where(f => f.SalesReturnId == created.Return.Id).ToListAsync(Token);
            Assert.Equal(150m, refunds.Single(f => f.RefundMethod == RefundMethod.ExchangeCredit).Amount);
            var cash = refunds.Single(f => f.RefundMethod == RefundMethod.Cash);
            Assert.Equal(50m, cash.Amount); Assert.Equal(RefundStatus.Completed, cash.Status); Assert.Equal(Signature, cash.ProofFileUrl);
        }

        // B. Online original, new goods dearer (250 for 200): waits for payOS; reminded after a day, cancelled after three.
        var b = await Original(PaymentMethod.PayOs, 250m);
        var online = await Admin(e => e.Exchanges.CreateAsync(b.Request, false, Token));
        Assert.Equal("ONLINE", online.Settlement!.OriginalSettlement);
        var waiting = await Admin(e => e.Exchanges.ApproveAsync(online.Id, Token));
        Assert.Equal("PENDING_CONFIRMATION", waiting.Replacement!.OrderStatus); Assert.Equal(50m, waiting.Replacement.RemainingToPay);
        Assert.NotNull(waiting.Settlement!.PaymentDueAt);
        clock.Offset = TimeSpan.FromDays(1.5);
        Assert.Equal(1, await Admin(e => e.Expiry.RemindAsync(10, Token)));
        Assert.Equal(0, await Admin(e => e.Expiry.RemindAsync(10, Token)));
        Assert.Empty(await Admin(e => e.Expiry.DueAsync(10, Token)));
        clock.Offset = TimeSpan.FromDays(3.1);
        Assert.Contains(online.Id, await Admin(e => e.Expiry.DueAsync(10, Token)));
        Assert.True(await Admin(e => e.Expiry.ExpireAsync(online.Id, Token)));
        clock.Offset = TimeSpan.Zero;
        var expired = await Admin(e => e.Exchanges.GetAsync(online.Id, false, Token));
        Assert.Equal("CANCELLED", expired.Status); Assert.Equal("CANCELLED", expired.Return.Status); Assert.Equal("CANCELLED", expired.Replacement!.OrderStatus);
        await using (var check = session.NewContext())
        {
            var voided = await check.Refunds.SingleAsync(f => f.OrderId == waiting.ReplacementOrderId, Token);
            Assert.Equal(RefundMethod.ExchangeCredit, voided.RefundMethod); Assert.Equal(RefundStatus.Completed, voided.Status); Assert.Equal(200m, voided.Amount);
            Assert.False(await check.StockMovements.AnyAsync(m => m.SalesReturnId == online.Return.Id, Token));
        }

        // C. Credit original (200 owed), new goods dearer (250): a CREDIT replacement; 50 more debt, the old debt unchanged.
        // The original was bought with a plan, so the difference is paid under the same terms (50 is too little to split).
        var c = await Original(null, 250m, AgriSage.Domain.Features.Debt.CreditTerms.InInstallments(6, 2, 0.8m, 1.2m));
        var tooMuch = await Original(null, 2_000_000m);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Admin(e => e.Exchanges.CreateAsync(tooMuch.Request, false, Token)));
        var onCredit = await Admin(e => e.Exchanges.CreateAsync(c.Request, false, Token));
        var creditApproved = await Admin(e => e.Exchanges.ApproveAsync(onCredit.Id, Token));
        Assert.Equal("CONFIRMED", creditApproved.Replacement!.OrderStatus); Assert.Null(creditApproved.Settlement!.PaymentDueAt);
        var creditTrip = await Dispatch(creditApproved.ReplacementOrderId!.Value);
        await As(driver, "DELIVERY_STAFF", e => e.Attempts.CompleteAsync(creditTrip.Delivery, creditTrip.Attempt,
            new([new(creditTrip.Allocation, creditTrip.Quantity)], "Nông dân", Proof, ExchangeDecidedBy: owner.Id), Token));
        await using (var check = session.NewContext())
        {
            Assert.Equal(SettlementType.Credit, (await check.Orders.SingleAsync(o => o.Id == creditApproved.ReplacementOrderId, Token)).SettlementType);
            Assert.Equal(50m, await check.DebtEntries.Where(d => d.OrderId == creditApproved.ReplacementOrderId).SumAsync(d => d.OutstandingAmount, Token));
            var added = await check.DebtEntries.SingleAsync(d => d.OrderId == creditApproved.ReplacementOrderId, Token);
            Assert.Equal((CreditPlanType.Installments, 1, 2, 0.8m, 1.2m, added.ReceivedOn!.Value.AddMonths(1)),
                (added.PlanType!.Value, added.InstallmentCount, added.InterestFreeMonths!.Value, added.MonthlyInterestRate!.Value, added.OverdueMonthlyRate!.Value, added.DueDate));
            Assert.Equal(200m, await check.DebtEntries.Where(d => d.OrderId == c.Order.Id).SumAsync(d => d.OutstandingAmount, Token));
            Assert.Equal(0m, (await check.SalesReturns.SingleAsync(r => r.Id == onCredit.Return.Id, Token)).TotalDebtAdjustment);
        }

        // D. Credit original (200 owed), new goods cheaper (150): the debt drops by 50; no money moves.
        var d = await Original(null, 150m);
        var lower = await Admin(e => e.Exchanges.CreateAsync(d.Request, false, Token));
        var lowerApproved = await Admin(e => e.Exchanges.ApproveAsync(lower.Id, Token));
        var lowerTrip = await Dispatch(lowerApproved.ReplacementOrderId!.Value);
        await As(driver, "DELIVERY_STAFF", e => e.Attempts.CompleteAsync(lowerTrip.Delivery, lowerTrip.Attempt,
            new([new(lowerTrip.Allocation, lowerTrip.Quantity)], "Nông dân", Proof, ExchangeDecidedBy: owner.Id), Token));
        var lowerDone = await Admin(e => e.Exchanges.GetAsync(lower.Id, false, Token));
        Assert.Equal("COMPLETED", lowerDone.Status); Assert.Equal("COMPLETED", lowerDone.Return.Status);
        Assert.Equal(50m, lowerDone.Return.TotalDebtAdjustment);
        await using (var check = session.NewContext())
            Assert.Equal(150m, await check.DebtEntries.Where(x => x.OrderId == d.Order.Id).SumAsync(x => x.OutstandingAmount, Token));

        // E. Refused at the door: nothing is exchanged; the note, the replacement and the exchange are cancelled.
        var e5 = await Original(PaymentMethod.Cash, 150m);
        var refusedRequest = await Admin(e => e.Exchanges.CreateAsync(e5.Request, false, Token));
        var refusedApproved = await Admin(e => e.Exchanges.ApproveAsync(refusedRequest.Id, Token));
        var refusedTrip = await Dispatch(refusedApproved.ReplacementOrderId!.Value);
        var refusal = new CompleteAttemptRequest([], FailureReasonCode: "EXCHANGE_REFUSED", ExchangeDecidedBy: owner.Id);
        await Assert.ThrowsAsync<BusinessRuleException>(() => As(driver, "DELIVERY_STAFF", e => e.Attempts.CompleteAsync(refusedTrip.Delivery, refusedTrip.Attempt, refusal, Token)));
        await As(driver, "DELIVERY_STAFF", e => e.Attempts.CompleteAsync(refusedTrip.Delivery, refusedTrip.Attempt,
            refusal with { ProofImageUrl = Proof, Note = "Bao đã bị mở" }, Token));
        var refused = await Admin(e => e.Exchanges.GetAsync(refusedRequest.Id, false, Token));
        Assert.Equal("REJECTED", refused.Status); Assert.Equal("CANCELLED", refused.Return.Status);
        Assert.NotEqual("CANCELLED", refused.Replacement!.OrderStatus);
        Assert.Equal("Bao đã bị mở", refused.Settlement!.DoorFailureReason);
        await using (var beforeReturn = session.NewContext())
        {
            Assert.Equal(9, (await beforeReturn.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == e5.NewLot.Id, Token)).Balance.QuantityOnHand);
            Assert.Null((await beforeReturn.Deliveries.SingleAsync(x => x.Id == refusedTrip.Delivery, Token)).StockReturnedAt);
        }
        await Assert.ThrowsAsync<BusinessRuleException>(() => As(driver, "DELIVERY_STAFF", e => e.Attempts.StartAsync(refusedTrip.Delivery, new(), Token)));
        await Admin(e => e.Preparation.ReceiveRemainderAsync(refusedTrip.Delivery, new("Nhận lại hàng đổi bị từ chối", true), Token));
        Assert.Equal("CANCELLED", (await Admin(e => e.Exchanges.GetAsync(refusedRequest.Id, false, Token))).Replacement!.OrderStatus);
        await using (var check = session.NewContext())
        {
            Assert.Equal(DeliveryStatus.Cancelled, (await check.Deliveries.SingleAsync(x => x.Id == refusedTrip.Delivery, Token)).Status);
            Assert.Equal(10, (await check.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == e5.NewLot.Id, Token)).Balance.QuantityOnHand);
            Assert.Equal(0, (await check.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == e5.NewLot.Id, Token)).Balance.QuantityReserved);
        }

        // F. Online original, new goods cheaper: refund by bank transfer only; pending at the door, then recorded by staff.
        var f = await Original(PaymentMethod.PayOs, 150m);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Admin(e => e.Exchanges.CreateAsync(f.Request, false, Token)));
        var transfer = await Admin(e => e.Exchanges.CreateAsync(f.Request with
        {
            RequestKey = Guid.NewGuid(), RefundMethod = "BANK_TRANSFER", RefundBank = new("Vietcombank", "0123456789", "NONG DAN"),
        }, false, Token));
        var transferApproved = await Admin(e => e.Exchanges.ApproveAsync(transfer.Id, Token));
        var transferTrip = await Dispatch(transferApproved.ReplacementOrderId!.Value);
        await As(driver, "DELIVERY_STAFF", e => e.Attempts.CompleteAsync(transferTrip.Delivery, transferTrip.Attempt,
            new([new(transferTrip.Allocation, transferTrip.Quantity)], "Nông dân", Proof, ExchangeDecidedBy: owner.Id), Token));
        var owed = await Admin(e => e.Exchanges.GetAsync(transfer.Id, false, Token));
        Assert.Equal("COMPLETED", owed.Status); Assert.Equal(50m, owed.Settlement!.TransferDue); Assert.NotEqual("COMPLETED", owed.Return.Status);
        var paidBack = await Admin(e => e.Exchanges.CompleteRefundAsync(transfer.Id, new("FT2612070001", Proof), Token));
        Assert.Equal(0m, paidBack.Settlement!.TransferDue); Assert.Equal("COMPLETED", paidBack.Return.Status);

        output.WriteLine("One-trip exchange cases passed; isolated schema and fixtures roll back on disposal.");
    }
}
