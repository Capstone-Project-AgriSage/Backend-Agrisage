using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Tests.TestDoubles;
using AgriSage.Application.Features.Customers;
using AgriSage.Application.Features.Deliveries;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Payments;
using AgriSage.Application.Features.Pricing;
using AgriSage.Application.Features.Reports;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Services;
using AgriSage.IntegrationTests.Infrastructure.Payments;
using AgriSage.IntegrationTests.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.IntegrationTests.Infrastructure.OnlineOrders;

// FLOW_2 §7–9 (tasks F2.5–F2.7) against PostgreSQL; every session rolls back. Covers the "must prove" list of §10:
// planned quantity limit, lot change history + reservation move, delivery-staff scope, 20 → 18 + 2, proof required,
// one attempt in progress, a failed attempt posts nothing, two trips complete the order, Farmer tracking and the report.
[Collection(RealDb.WalkInPriceListCollection)]
public class DeliveryDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private const string Proof = "https://cdn.example.com/2026/10/0123456789abcdef0123456789abcdef.jpg";

    // Only "https://cdn.example.com/<key>" is this store's delivery photo.
    private sealed class FakeStorage : IFileStorageService
    {
        public Task<StoredFileResult> UploadAsync(FileUploadRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task DeleteAsync(string storageKey, StorageArea area, CancellationToken cancellationToken) => Task.CompletedTask;

        public string? KeyFromPublicUrl(string url, StorageArea area) =>
            area == StorageArea.DeliveryProofs && url.StartsWith("https://cdn.example.com/", StringComparison.Ordinal)
                ? url["https://cdn.example.com/".Length..]
                : null;
    }

    private sealed class Env(OnlineOrderTestData data)
    {
        private readonly NpgsqlErrorClassifier _errors = new();
        private readonly DateTimeProvider _clock = new();

        public OnlineOrderTestData Data { get; } = data;

        private AgriSageDbContext Context => Data.Context;

        private AuditTrail Audit => new(Context, Data.User, _clock);

        private RowLockService Locks => new(Context);

        private OrderQueries OrderQueries => new(Context);

        private DeliveryAccess Access => new(Context, Data.User);

        private DeliveryQueries Queries => new(Context);

        public OrderService Orders => new(Context, new OrderBuilder(Context, new PriceResolver(Context), Data.User, _clock, Audit, new AgriSage.Application.Features.Credit.CreditEligibilityService(Context, _clock)),
            OrderQueries, Data.User, _clock, _errors, Audit);

        public OrderConfirmationService Confirmation => new(Context, Locks,
            new OrderConfirmer(Context, Locks, new StubOrderSettlementGuard(), Data.User, _clock, Audit), OrderQueries, _clock,
            _errors, Audit);

        public DeliveryService Deliveries => new(Context, Access, Queries, Locks, _clock, _errors, Audit, new OrderPrepaymentLedger(Context), new FulfillmentPostingService(Context, Locks,
            new StubFulfillmentFinancialPosting(new OrderPrepaymentLedger(Context)),
            new OrderPaymentCancellation(Context, Locks, new FakePaymentGateway(), _clock, Audit)));

        public DeliveryAttemptService Attempts => new(Context, Access, Queries, new DeliveryProofUrls(new FakeStorage()),
            new FulfillmentPostingService(Context, Locks, new StubFulfillmentFinancialPosting(new OrderPrepaymentLedger(Context)),
                new OrderPaymentCancellation(Context, Locks, new FakePaymentGateway(), _clock, Audit)),
            Locks, _clock, Audit,
            new AgriSage.Application.Features.Exchanges.ExchangeCashHandover(Context, Locks, Audit, new DeliveryProofUrls(new FakeStorage())),
            OneTrip());

        // One-trip exchange step of the attempt (unused by these deliveries, which carry no exchange).
        private AgriSage.Application.Features.Exchanges.ExchangeOneTrip OneTrip()
        {
            var sources = new AgriSage.Application.Features.Returns.ReturnSources(Context);
            var queries = new AgriSage.Application.Features.Returns.SalesReturnQueries(Context, sources, _clock);
            var returns = new AgriSage.Application.Features.Returns.SalesReturnService(Context, Locks, Data.User, _clock, Audit, queries, sources,
                new AgriSage.Application.Features.Debt.DebtReturnPosting(Context, Locks, _clock, Audit));
            var canceller = new OrderCanceller(Context, Locks, new StubOrderSettlementGuard(),
                new OrderPaymentCancellation(Context, Locks, new FakePaymentGateway(), _clock, Audit));
            return new(Context, Locks, _clock, Audit, queries, returns, canceller, new DeliveryProofUrls(new FakeStorage()));
        }

        public DeliveryIncidentService Incidents => new(Context, Access, new DeliveryProofUrls(new FakeStorage()), Locks, _clock, Audit,
            new StockAdjustmentPosting(Context, _clock), Data.User);

        public MyDeliveryService Mine => new(Context, new CurrentFarmer(Context, Data.User), Queries);

        public DeliveryReportService Report => new(Context);

        public DeliveryPreparationService Preparation => new(Context, Access, Locks, _clock, Audit, Queries, null);
    }

    private sealed record Setup(
        Env Env,
        OnlineOrderTestData.Priced Product,
        (Guid UserId, Guid MemberId, string Name) Driver,
        Guid EarlyLot,
        Guid LateLot);

    // A product with two lots (FEFO: early before late) and a DELIVERY_STAFF driver. The session acts as the store owner.
    private static async Task<Setup> PrepareAsync(RealDb.Session session, long early = 12, long late = 50)
    {
        var data = await OnlineOrderTestData.PrepareAsync(session);
        var product = await data.NewProductAsync();
        var driver = await data.NewMemberAsync(RoleCode.DeliveryStaff);
        var earlyLot = await data.NewLotAsync(product.StoreProductId, $"E-{OnlineOrderTestData.Tag()}", early, Today.AddDays(30));
        var lateLot = await data.NewLotAsync(product.StoreProductId, $"L-{OnlineOrderTestData.Tag()}", late, Today.AddDays(90));
        data.ActAsStaff();

        return new Setup(new Env(data), product, driver, earlyLot.Id, lateLot.Id);
    }

    private static readonly DeliveryAddressRequest Address = new("Nguyen Van A", "0901234567", "Ap 3", "Can Tho");

    // A registered Farmer the session sells to; the session stays the store owner. Walk-in buyers cannot order delivery.
    private static async Task<Guid> BuyerAsync(Setup s)
    {
        var farmer = await s.Env.Data.ActAsNewFarmerAsync();
        s.Env.Data.ActAsStaff();
        return farmer.ProfileId;
    }

    // A confirmed DELIVERY order of `bottles` bottles (for a new Farmer unless one is given); stock reserved FEFO.
    private static async Task<OrderResponse> ConfirmedOrderAsync(Setup s, long bottles, Guid? farmerProfileId = null)
    {
        farmerProfileId ??= await BuyerAsync(s);
        var order = await s.Env.Orders.CreateAsync(
            new CreateCounterOrderRequest("REGISTERED", "FULL_PAYMENT", "DELIVERY",
                [new OrderItemRequest(s.Product.StoreProductId, s.Product.BottleId, bottles)], farmerProfileId,
                DeliveryAddress: Address),
            Token);

        var confirmed = await s.Env.Confirmation.ConfirmAsync(order.Id, Token);
        await TestOrderPayments.PayInFullAsync(s.Env.Data.Context, order.Id, Token);
        return confirmed;
    }

    private static async Task<DeliveryResponse> DispatchedAsync(Setup s, Guid orderId, Guid orderItemId, long planned)
    {
        var delivery = await s.Env.Deliveries.CreateAsync(new CreateDeliveryRequest(orderId, [new(orderItemId, planned)]), Token);
        await s.Env.Deliveries.AssignAsync(delivery.Id, new(s.Driver.UserId), Token);

        return await s.Env.Deliveries.DispatchAsync(delivery.Id, Token);
    }

    private static CompleteAttemptRequest Delivered(DeliveryAttemptResponse attempt, long quantity) =>
        new([new DeliveredItemRequest(attempt.Items.Single().AllocationId, quantity)], "Người nhận", Proof);

    [RealDbFact]
    public async Task Planned_quantity_across_active_notes_is_limited_and_lots_follow_the_reservation_fefo()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var order = await ConfirmedOrderAsync(s, 20); // reserved: 12 early + 8 late
        var item = order.Items.Single().Id;

        var first = await s.Env.Deliveries.CreateAsync(new CreateDeliveryRequest(order.Id, [new(item, 15)]), Token);
        Assert.Equal("DRAFT", first.Status);
        Assert.StartsWith("DL-", first.DeliveryNumber);
        Assert.Equal("Ap 3", first.DeliveryAddress.AddressLine); // the order's address
        var allocations = first.Items.Single().Allocations;
        Assert.Equal([(s.EarlyLot, 12L), (s.LateLot, 3L)], allocations.Select(a => (a.InventoryLotId, a.AllocatedBaseQuantity)));

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            s.Env.Deliveries.CreateAsync(new CreateDeliveryRequest(order.Id, [new(item, 6)]), Token));
        Assert.Contains("items[0]", error.Errors!.Keys);

        var second = await s.Env.Deliveries.CreateAsync(
            new CreateDeliveryRequest(order.Id, [new(item, 5)], new DeliveryAddressRequest("Tran B", "+84 912 345 678", "Ap 5", "Hau Giang")),
            Token);
        Assert.Equal((s.LateLot, 5L), (second.Items.Single().Allocations.Single().InventoryLotId, second.Items.Single().Allocations.Single().AllocatedBaseQuantity));
        Assert.Equal("0912345678", second.DeliveryAddress.RecipientPhone);

        // A cancelled note frees its quantity for a new note.
        await s.Env.Deliveries.CancelAsync(second.Id, new("Đổi lịch"), Token);
        await s.Env.Deliveries.CreateAsync(new CreateDeliveryRequest(order.Id, [new(item, 5)]), Token);
        Assert.Equal(3, (await s.Env.Deliveries.ListForOrderAsync(order.Id, Token)).Count);
    }

    [RealDbFact]
    public async Task A_note_is_only_for_a_confirmed_delivery_order()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var pending = await s.Env.Orders.CreateAsync(
            new CreateCounterOrderRequest("REGISTERED", "FULL_PAYMENT", "DELIVERY",
                [new OrderItemRequest(s.Product.StoreProductId, s.Product.BottleId, 2)], await BuyerAsync(s), DeliveryAddress: Address), Token);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            s.Env.Deliveries.CreateAsync(new CreateDeliveryRequest(pending.Id, [new(pending.Items.Single().Id, 2)]), Token));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            s.Env.Deliveries.CreateAsync(new CreateDeliveryRequest(Guid.NewGuid(), [new(Guid.NewGuid(), 1)]), Token));
    }

    [RealDbFact]
    public async Task Changing_lots_keeps_the_old_allocation_as_history_and_moves_the_reservation()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var order = await ConfirmedOrderAsync(s, 10); // all 10 reserved on the early lot
        var delivery = await s.Env.Deliveries.CreateAsync(new CreateDeliveryRequest(order.Id, [new(order.Items.Single().Id, 10)]), Token);
        var item = delivery.Items.Single();
        Assert.Equal((12L, 10L), await s.Env.Data.BalanceAsync(s.EarlyLot));

        // 4 stay on the early lot, 6 move to the late lot.
        var changed = await s.Env.Deliveries.ChangeLotsAsync(delivery.Id, item.Id,
            new ChangeLotsRequest([new(s.EarlyLot, 4), new(s.LateLot, 6)]), Token);

        var allocations = changed.Items.Single().Allocations;
        Assert.Equal(3, allocations.Count);
        Assert.Equal("RELEASED", allocations.Single(a => a.Id == item.Allocations.Single().Id).Status);
        Assert.Equal(6L, allocations.Single(a => a.InventoryLotId == s.LateLot).AllocatedBaseQuantity);
        Assert.Equal((12L, 4L), await s.Env.Data.BalanceAsync(s.EarlyLot));
        Assert.Equal((50L, 6L), await s.Env.Data.BalanceAsync(s.LateLot));
        var reserved = await s.Env.Data.Context.InventoryReservations.AsNoTracking().Include(r => r.Items)
            .SingleAsync(r => r.OrderId == order.Id, Token);
        Assert.Equal(10L, reserved.RemainingQuantity);
        Assert.Equal(6L, reserved.Items.Single(i => i.InventoryLotId == s.LateLot).RemainingQuantity);

        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Env.Deliveries.ChangeLotsAsync(delivery.Id, item.Id,
            new ChangeLotsRequest([new(s.LateLot, 9)]), Token)); // must add up to the 10 not yet delivered
    }

    [RealDbFact]
    public async Task Delivery_staff_only_reach_the_deliveries_assigned_to_them()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var other = await s.Env.Data.NewMemberAsync(RoleCode.DeliveryStaff);
        var order = await ConfirmedOrderAsync(s, 4);
        var delivery = await DispatchedAsync(s, order.Id, order.Items.Single().Id, 4);

        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        Assert.Equal(delivery.Id, (await s.Env.Deliveries.GetAsync(delivery.Id, Token)).Id);
        Assert.Contains((await s.Env.Deliveries.ListAsync(new DeliveryListRequest(), Token)).Items, d => d.Id == delivery.Id);
        await Assert.ThrowsAsync<ForbiddenException>(() => s.Env.Deliveries.DispatchAsync(delivery.Id, Token));

        s.Env.Data.ActAs(other.UserId, "DELIVERY_STAFF");
        await Assert.ThrowsAsync<NotFoundException>(() => s.Env.Deliveries.GetAsync(delivery.Id, Token));
        Assert.DoesNotContain((await s.Env.Deliveries.ListAsync(new DeliveryListRequest(), Token)).Items, d => d.Id == delivery.Id);
        await Assert.ThrowsAsync<NotFoundException>(() => s.Env.Attempts.StartAsync(delivery.Id, new(), Token));

        // Only DELIVERY_STAFF members can be assigned.
        s.Env.Data.ActAsStaff();
        var sales = await s.Env.Data.NewMemberAsync(RoleCode.SalesStaff);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Env.Deliveries.AssignAsync(delivery.Id, new(sales.UserId), Token));
    }

    [RealDbFact]
    public async Task Design_example_20_delivered_as_18_then_2_completes_the_order()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session, early: 30);
        var order = await ConfirmedOrderAsync(s, 20);
        var delivery = await DispatchedAsync(s, order.Id, order.Items.Single().Id, 20);
        Assert.Equal("OUT_FOR_DELIVERY", delivery.Status);

        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        var first = await s.Env.Attempts.StartAsync(delivery.Id, new(), Token);
        Assert.Equal(first.Id, (await s.Env.Attempts.StartAsync(delivery.Id, new(), Token)).Id);
        Assert.Equal(20L, first.Items.Single().AttemptedBaseQuantity);

        var afterFirst = await s.Env.Attempts.CompleteAsync(delivery.Id, first.Id, Delivered(first, 18) with { FailureReasonCode = "customer_absent" }, Token);
        Assert.Equal("PARTIALLY_DELIVERED", afterFirst.Status);
        var attempt1 = afterFirst.Attempts.Single();
        Assert.Equal("PARTIAL_SUCCESS", attempt1.Status);
        Assert.Equal((18L, 2L), (attempt1.Items.Single().DeliveredBaseQuantity, attempt1.Items.Single().FailedBaseQuantity));
        Assert.Equal("CUSTOMER_ABSENT", attempt1.FailureReasonCode);
        var movement = await s.Env.Data.Context.StockMovements.AsNoTracking().Include(m => m.Items)
            .SingleAsync(m => m.Id == attempt1.SaleStockMovementId, Token);
        Assert.Equal(StockMovementType.Sale, movement.MovementType);
        Assert.Equal(delivery.Id, movement.DeliveryId);
        Assert.Equal("PARTIALLY_FULFILLED", (await new OrderQueries(s.Env.Data.Context).GetAsync(order.Id, Token)).Status);
        Assert.Equal((10L, 0L), await s.Env.Data.BalanceAsync(s.EarlyLot)); // all 20 already issued at dispatch

        s.Env.Data.ActAsStaff();
        await s.Env.Deliveries.DispatchAsync(delivery.Id, Token);
        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        var second = await s.Env.Attempts.StartAsync(delivery.Id, new(), Token);
        Assert.Equal(2L, second.Items.Single().AttemptedBaseQuantity);
        var done = await s.Env.Attempts.CompleteAsync(delivery.Id, second.Id, Delivered(second, 2), Token);

        Assert.Equal("DELIVERED", done.Status);
        Assert.Equal("DELIVERED", done.Items.Single().Status);
        Assert.Equal("COMPLETED", (await new OrderQueries(s.Env.Data.Context).GetAsync(order.Id, Token)).Status);
        Assert.Equal((10L, 0L), await s.Env.Data.BalanceAsync(s.EarlyLot));
    }

    [RealDbFact]
    public async Task Proof_and_receiver_are_required_and_only_this_stores_photos_are_accepted()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var order = await ConfirmedOrderAsync(s, 3);
        var delivery = await DispatchedAsync(s, order.Id, order.Items.Single().Id, 3);
        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        var attempt = await s.Env.Attempts.StartAsync(delivery.Id, new(), Token);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            s.Env.Attempts.CompleteAsync(delivery.Id, attempt.Id, Delivered(attempt, 3) with { ProofImageUrl = null }, Token));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            s.Env.Attempts.CompleteAsync(delivery.Id, attempt.Id, Delivered(attempt, 3) with { ReceiverName = " " }, Token));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            s.Env.Attempts.CompleteAsync(delivery.Id, attempt.Id, Delivered(attempt, 3) with { ProofImageUrl = "https://evil.example/x.jpg" }, Token));

        await s.Env.Attempts.CompleteAsync(delivery.Id, attempt.Id, Delivered(attempt, 3), Token);
        Assert.True(await new DeliveryProofUsage(s.Env.Data.Context).IsUsedAsync(Proof["https://cdn.example.com/".Length..], Token));
    }

    [RealDbFact]
    public async Task A_failed_attempt_posts_nothing_and_waits_for_a_retry()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var order = await ConfirmedOrderAsync(s, 5);
        var delivery = await DispatchedAsync(s, order.Id, order.Items.Single().Id, 5);
        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        var attempt = await s.Env.Attempts.StartAsync(delivery.Id, new(), Token);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            s.Env.Attempts.CompleteAsync(delivery.Id, attempt.Id, new CompleteAttemptRequest(), Token)); // reason required
        var after = await s.Env.Attempts.CompleteAsync(delivery.Id, attempt.Id, new CompleteAttemptRequest(FailureReasonCode: "UNREACHABLE"), Token);

        Assert.Equal("RETRY_PENDING", after.Status);
        Assert.Equal("FAILED", after.Attempts.Single().Status);
        Assert.Null(after.Attempts.Single().SaleStockMovementId);
        Assert.Equal(1, await s.Env.Data.Context.StockMovements.AsNoTracking().CountAsync(m => m.OrderId == order.Id, Token));
        Assert.Equal(delivery.IssueStockMovementId, (await s.Env.Data.Context.StockMovements.AsNoTracking()
            .SingleAsync(m => m.OrderId == order.Id, Token)).Id);
        Assert.Equal((7L, 0L), await s.Env.Data.BalanceAsync(s.EarlyLot));
        Assert.Equal("OUT_FOR_DELIVERY", (await new OrderQueries(s.Env.Data.Context).GetAsync(order.Id, Token)).Status);
    }

    [RealDbFact]
    public async Task Two_trips_complete_the_order()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var order = await ConfirmedOrderAsync(s, 20);
        var item = order.Items.Single().Id;

        foreach (var planned in new long[] { 12, 8 })
        {
            var trip = await DispatchedAsync(s, order.Id, item, planned);
            s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
            var attempt = await s.Env.Attempts.StartAsync(trip.Id, new(), Token);
            var total = attempt.Items.Sum(i => i.AttemptedBaseQuantity);
            var done = await s.Env.Attempts.CompleteAsync(trip.Id, attempt.Id,
                new(attempt.Items.Select(i => new DeliveredItemRequest(i.AllocationId, i.AttemptedBaseQuantity)).ToList(), "Người nhận", Proof),
                Token);
            Assert.Equal("DELIVERED", done.Status);
            Assert.Equal(planned, total);
            s.Env.Data.ActAsStaff();
        }

        Assert.Equal("COMPLETED", (await new OrderQueries(s.Env.Data.Context).GetAsync(order.Id, Token)).Status);
        Assert.Equal(2, await s.Env.Data.Context.StockMovements.AsNoTracking().CountAsync(m => m.OrderId == order.Id, Token));
    }

    [RealDbFact]
    public async Task Incidents_are_recorded_and_only_a_posted_adjustment_can_be_linked()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var order = await ConfirmedOrderAsync(s, 4);
        var delivery = await DispatchedAsync(s, order.Id, order.Items.Single().Id, 4);
        var allocation = delivery.Items.Single().Allocations.Single().Id;

        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        var incident = await s.Env.Incidents.ReportAsync(delivery.Id,
            new ReportIncidentRequest("damaged", "Rách 1 bao", AllocationId: allocation, AffectedBaseQuantity: 1, EvidenceImageUrl: Proof), Token);
        Assert.Equal("DAMAGED", incident.IncidentType);
        Assert.Equal("OPEN", incident.Status);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Env.Incidents.ReportAsync(delivery.Id,
            new ReportIncidentRequest("DAMAGED", "Quá số lượng", AllocationId: allocation, AffectedBaseQuantity: 5), Token));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            s.Env.Incidents.ResolveAsync(delivery.Id, incident.Id, new("NO_ACTION"), Token)); // Operate only

        s.Env.Data.ActAsStaff();
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            s.Env.Incidents.ResolveAsync(delivery.Id, incident.Id, new("WRITE_OFF", RelatedStockMovementId: Guid.NewGuid()), Token));
        var resolved = await s.Env.Incidents.ResolveAsync(delivery.Id, incident.Id, new("NO_ACTION", "Khách vẫn nhận"), Token);
        Assert.Equal("RESOLVED", resolved.Status);
        Assert.Equal("NO_ACTION", resolved.ResolutionType);
        Assert.Single(await s.Env.Incidents.ListAsync(delivery.Id, Token));
    }

    // D4 + D3 (same lot): reported damaged goods cannot be handed over; the open incident stops the next trip; the write-off
    // takes sound goods of the same lot when it has free stock, so the delivery keeps its quantity.
    [RealDbFact]
    public async Task Damaged_goods_block_handover_and_dispatch_until_written_off_from_the_same_lot()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var order = await ConfirmedOrderAsync(s, 4); // 4 reserved on the early lot (12 on hand)
        var delivery = await DispatchedAsync(s, order.Id, order.Items.Single().Id, 4);
        var allocation = delivery.Items.Single().Allocations.Single().Id;

        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        var incident = await s.Env.Incidents.ReportAsync(delivery.Id,
            new ReportIncidentRequest("DAMAGED", "Bể 1 chai", AllocationId: allocation, AffectedBaseQuantity: 1), Token);
        var attempt = await s.Env.Attempts.StartAsync(delivery.Id, new(), Token);
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            s.Env.Attempts.CompleteAsync(delivery.Id, attempt.Id, Delivered(attempt, 4), Token));
        var partial = await s.Env.Attempts.CompleteAsync(delivery.Id, attempt.Id, Delivered(attempt, 3) with { FailureReasonCode = "DAMAGED" }, Token);
        Assert.Equal("PARTIALLY_DELIVERED", partial.Status);
        Assert.Single(await s.Env.Incidents.ListAsync(delivery.Id, Token)); // the driver's own incident; none added

        s.Env.Data.ActAsStaff();
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Env.Deliveries.DispatchAsync(delivery.Id, Token));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Env.Incidents.ResolveAsync(delivery.Id, incident.Id, new("WRITE_OFF"), Token));
        await Assert.ThrowsAsync<DomainException>(() => s.Env.Incidents.ResolveAsync(delivery.Id, incident.Id, new("RETRY_DELIVERY"), Token));

        await s.Env.Preparation.ReceiveRemainderAsync(delivery.Id, new("Nhận lại chai hỏng", true), Token);
        var resolved = await s.Env.Incidents.WriteOffAsync(delivery.Id, incident.Id, new WriteOffIncidentRequest(), Token);
        Assert.Equal(("RESOLVED", "REPLACE_GOODS"), (resolved.Status, resolved.ResolutionType));
        var movement = await s.Env.Data.Context.StockMovements.AsNoTracking().Include(m => m.Items)
            .SingleAsync(m => m.Id == resolved.RelatedStockMovementId, Token);
        Assert.Equal((StockMovementType.AdjustmentOut, "DAMAGED", -1L), (movement.MovementType, movement.ReasonCode, movement.Items.Single().QuantityDeltaBase));
        Assert.Equal((8L, 1L), await s.Env.Data.BalanceAsync(s.EarlyLot)); // 12 − 3 sold − 1 damaged; 1 still reserved

        // The same adjustment cannot resolve another incident.
        var other = await s.Env.Incidents.ReportAsync(delivery.Id, new ReportIncidentRequest("DAMAGED", "Móp thùng"), Token);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Env.Incidents.ResolveAsync(delivery.Id, other.Id,
            new("WRITE_OFF", RelatedStockMovementId: movement.Id), Token));
        await Assert.ThrowsAsync<DomainException>(() => s.Env.Incidents.ResolveAsync(delivery.Id, other.Id, new("NO_ACTION"), Token)); // note required
        await s.Env.Incidents.ResolveAsync(delivery.Id, other.Id, new("NO_ACTION", "Thùng móp nhẹ, hàng bên trong còn tốt"), Token);

        delivery = await DispatchedAsync(s, order.Id, order.Items.Single().Id, 1);
        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        var last = await s.Env.Attempts.StartAsync(delivery.Id, new(), Token);
        Assert.Equal("DELIVERED", (await s.Env.Attempts.CompleteAsync(delivery.Id, last.Id, Delivered(last, 1), Token)).Status);
    }

    // D3 without free stock: the damaged quantity leaves the delivery and the reservation; the delivery cannot leave until
    // the lots are changed. With a replacement lot the delivery stays whole.
    [RealDbFact]
    public async Task A_write_off_without_free_stock_needs_new_lots_and_a_replacement_lot_keeps_the_delivery_whole()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session, early: 6);
        var order = await ConfirmedOrderAsync(s, 6); // all 6 of the early lot reserved
        var delivery = await DispatchedAsync(s, order.Id, order.Items.Single().Id, 6);
        var item = delivery.Items.Single();
        var allocation = item.Allocations.Single().Id;

        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        var first = await s.Env.Incidents.ReportAsync(delivery.Id,
            new ReportIncidentRequest("DAMAGED", "Rách 1 bao", AllocationId: allocation, AffectedBaseQuantity: 1), Token);
        var second = await s.Env.Incidents.ReportAsync(delivery.Id,
            new ReportIncidentRequest("DAMAGED", "Rách thêm 1 bao", AllocationId: allocation, AffectedBaseQuantity: 1), Token);
        var attempt = await s.Env.Attempts.StartAsync(delivery.Id, new(), Token);
        await s.Env.Attempts.CompleteAsync(delivery.Id, attempt.Id, new CompleteAttemptRequest(FailureReasonCode: "DAMAGED"), Token);

        s.Env.Data.ActAsStaff();
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Env.Incidents.WriteOffAsync(delivery.Id, first.Id,
            new WriteOffIncidentRequest(BaseQuantity: 2), Token)); // the incident says 1
        await s.Env.Preparation.ReceiveRemainderAsync(delivery.Id, new("Nhận lại hàng để kiểm tra", true), Token);
        var written = await s.Env.Incidents.WriteOffAsync(delivery.Id, first.Id, new WriteOffIncidentRequest(), Token);
        Assert.Equal("WRITE_OFF", written.ResolutionType);
        Assert.Equal((5L, 5L), await s.Env.Data.BalanceAsync(s.EarlyLot));

        var replaced = await s.Env.Incidents.WriteOffAsync(delivery.Id, second.Id, new WriteOffIncidentRequest(ReplacementLotId: s.LateLot), Token);
        Assert.Equal("REPLACE_GOODS", replaced.ResolutionType);
        Assert.Equal((4L, 4L), await s.Env.Data.BalanceAsync(s.EarlyLot));
        Assert.Equal((50L, 1L), await s.Env.Data.BalanceAsync(s.LateLot));

        // One base unit is still missing from the delivery: no trip until the lots are changed.
        await Assert.ThrowsAsync<DomainException>(() => s.Env.Deliveries.DispatchAsync(delivery.Id, Token));
        delivery = await s.Env.Deliveries.CreateAsync(new(order.Id, [new(order.Items.Single().Id, 6,
            Lots: [new(s.EarlyLot, 4), new(s.LateLot, 2)])]), Token);
        await s.Env.Deliveries.AssignAsync(delivery.Id, new(s.Driver.UserId), Token);
        Assert.Equal((50L, 2L), await s.Env.Data.BalanceAsync(s.LateLot));
        Assert.Equal("OUT_FOR_DELIVERY", (await s.Env.Deliveries.DispatchAsync(delivery.Id, Token)).Status);
    }

    // D5 + D6: a refusal opens an incident at once; plain failures open one at the third unsuccessful attempt. Each stops
    // the next dispatch until the store decides; CANCEL_REMAINDER needs the delivery cancelled first.
    [RealDbFact]
    public async Task A_refusal_and_the_third_unsuccessful_attempt_need_a_store_decision()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var order = await ConfirmedOrderAsync(s, 2);
        var delivery = await DispatchedAsync(s, order.Id, order.Items.Single().Id, 2);

        async Task FailAsync(string reason)
        {
            s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
            var attempt = await s.Env.Attempts.StartAsync(delivery.Id, new(), Token);
            await s.Env.Attempts.CompleteAsync(delivery.Id, attempt.Id, new CompleteAttemptRequest(FailureReasonCode: reason), Token);
            s.Env.Data.ActAsStaff();
        }

        await FailAsync("CUSTOMER_REFUSED");
        var refused = Assert.Single(await s.Env.Incidents.ListAsync(delivery.Id, Token));
        Assert.Equal(("CUSTOMER_REFUSED", "OPEN"), (refused.IncidentType, refused.Status));
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Env.Deliveries.DispatchAsync(delivery.Id, Token));
        await s.Env.Incidents.ResolveAsync(delivery.Id, refused.Id, new("RETRY_DELIVERY", "Khách hẹn nhận lại chiều mai"), Token);

        await s.Env.Deliveries.DispatchAsync(delivery.Id, Token);
        await FailAsync("CUSTOMER_ABSENT"); // a plain failure: retried without a decision
        Assert.Single(await s.Env.Incidents.ListAsync(delivery.Id, Token));
        await s.Env.Deliveries.DispatchAsync(delivery.Id, Token);
        await FailAsync("UNREACHABLE");

        var limit = (await s.Env.Incidents.ListAsync(delivery.Id, Token)).Single(i => i.Status == "OPEN");
        Assert.Equal("UNREACHABLE", limit.IncidentType);
        Assert.Contains("3 lần", limit.Description);
        await Assert.ThrowsAsync<BusinessRuleException>(() => s.Env.Deliveries.DispatchAsync(delivery.Id, Token));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            s.Env.Incidents.ResolveAsync(delivery.Id, limit.Id, new("CANCEL_REMAINDER", "Khách không nhận nữa"), Token));
        await s.Env.Preparation.ReceiveRemainderAsync(delivery.Id, new("Khách không nhận nữa", true), Token);
        Assert.Equal("CANCEL_REMAINDER",
            (await s.Env.Incidents.ResolveAsync(delivery.Id, limit.Id, new("CANCEL_REMAINDER", "Khách không nhận nữa"), Token)).ResolutionType);
    }

    // D1: a FULL_PAYMENT order leaves only when the money paid and not yet used covers everything still to hand over.
    [RealDbFact]
    public async Task An_unpaid_full_payment_order_is_not_dispatched_until_it_is_paid_in_full()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var order = await s.Env.Orders.CreateAsync(
            new CreateCounterOrderRequest("REGISTERED", "FULL_PAYMENT", "DELIVERY",
                [new OrderItemRequest(s.Product.StoreProductId, s.Product.BottleId, 4)], await BuyerAsync(s), DeliveryAddress: Address), Token);
        order = await s.Env.Confirmation.ConfirmAsync(order.Id, Token);
        var delivery = await s.Env.Deliveries.CreateAsync(new CreateDeliveryRequest(order.Id, [new(order.Items.Single().Id, 4)]), Token);
        await s.Env.Deliveries.AssignAsync(delivery.Id, new(s.Driver.UserId), Token);

        var unpaid = await Assert.ThrowsAsync<BusinessRuleException>(() => s.Env.Deliveries.DispatchAsync(delivery.Id, Token));
        Assert.Contains($"Đơn {order.OrderNumber} chưa thanh toán đủ", unpaid.Message);
        Assert.Contains("còn thiếu", unpaid.Message);

        var part = decimal.Truncate(order.TotalAmount / 2);
        await TestOrderPayments.PayAsync(s.Env.Data.Context, order.Id, part, Token);
        var half = await Assert.ThrowsAsync<BusinessRuleException>(() => s.Env.Deliveries.DispatchAsync(delivery.Id, Token));
        var missing = (order.TotalAmount - part).ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) + " đ";
        Assert.Contains($"còn thiếu {missing}", half.Message);
        Assert.Equal("ASSIGNED", (await s.Env.Deliveries.GetAsync(delivery.Id, Token)).Status);

        await TestOrderPayments.PayInFullAsync(s.Env.Data.Context, order.Id, Token);
        Assert.Equal("OUT_FOR_DELIVERY", (await s.Env.Deliveries.DispatchAsync(delivery.Id, Token)).Status);
    }

    // D6: a cancelled note that leaves the order holding goods (and the Farmer's money) tells the store team, once nobody
    // else carries the rest; while another open note carries it, nothing is added.
    [RealDbFact]
    public async Task Cancelling_the_last_open_note_of_an_order_asks_the_store_to_follow_it_up()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var order = await ConfirmedOrderAsync(s, 4);
        var item = order.Items.Single().Id;
        var first = await s.Env.Deliveries.CreateAsync(new CreateDeliveryRequest(order.Id, [new(item, 2)]), Token);
        var second = await s.Env.Deliveries.CreateAsync(new CreateDeliveryRequest(order.Id, [new(item, 2)]), Token);

        await s.Env.Deliveries.CancelAsync(first.Id, new("Khách đổi lịch"), Token);
        Assert.False(await FollowUpsAsync(s).AnyAsync(Token));

        await s.Env.Deliveries.CancelAsync(second.Id, new("Khách đi vắng dài ngày"), Token);
        var followUp = await FollowUpsAsync(s).SingleAsync(Token);
        Assert.Equal(second.Id, followUp.EntityId);
        using (var values = System.Text.Json.JsonDocument.Parse(followUp.NewValues!))
        {
            Assert.Equal(order.OrderNumber, values.RootElement.GetProperty("orderNumber").GetString());
            Assert.Equal(order.TotalAmount, values.RootElement.GetProperty("paidAvailable").GetDecimal());
        }
        Assert.True(await s.Env.Data.Context.NotificationOutbox.AsNoTracking().AnyAsync(o => o.AuditLogId == followUp.Id, Token));
    }

    private static IQueryable<AgriSage.Domain.Features.Audit.Entities.AuditLog> FollowUpsAsync(Setup s) =>
        s.Env.Data.Context.AuditLogs.AsNoTracking().Where(a => a.Action == "DELIVERY_FOLLOW_UP_REQUIRED"
            && s.Env.Data.Context.Deliveries.Any(d => d.Id == a.EntityId && d.StoreId == a.StoreId));

    [RealDbFact]
    public async Task A_farmer_follows_only_their_own_orders_deliveries_in_packaging_units()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var farmer = await s.Env.Data.ActAsNewFarmerAsync();
        s.Env.Data.ActAsStaff();
        var order = await s.Env.Orders.CreateAsync(
            new CreateCounterOrderRequest("REGISTERED", "FULL_PAYMENT", "DELIVERY",
                [new OrderItemRequest(s.Product.StoreProductId, s.Product.BoxId, 2)], farmer.ProfileId, DeliveryAddress: Address), Token);
        await s.Env.Data.NewLotAsync(s.Product.StoreProductId, $"B-{OnlineOrderTestData.Tag()}", 60, Today.AddDays(60));
        order = await s.Env.Confirmation.ConfirmAsync(order.Id, Token);
        await TestOrderPayments.PayInFullAsync(s.Env.Data.Context, order.Id, Token);
        var delivery = await DispatchedAsync(s, order.Id, order.Items.Single().Id, 2);
        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        var attempt = await s.Env.Attempts.StartAsync(delivery.Id, new(), Token);
        // One box (6 base units) delivered, split over the lots FEFO chose.
        var left = 6L;
        var delivered = attempt.Items.Select(i => { var q = Math.Min(left, i.AttemptedBaseQuantity); left -= q; return new DeliveredItemRequest(i.AllocationId, q); }).ToList();
        await s.Env.Attempts.CompleteAsync(delivery.Id, attempt.Id, new(delivered, "Người nhận", Proof, "CUSTOMER_ABSENT"), Token);

        s.Env.Data.ActAs(farmer.UserId, "FARMER");
        var mine = Assert.Single(await s.Env.Mine.ListForMyOrderAsync(order.Id, Token));
        Assert.Equal("PARTIALLY_DELIVERED", mine.Status);
        Assert.Equal(s.Driver.Name, mine.AssignedTo!.FullName);
        var line = mine.Items.Single();
        Assert.Equal((2L, 1L, 1L), (line.PlannedQuantity, line.DeliveredQuantity, line.RemainingQuantity));
        Assert.Equal(Proof, mine.Attempts.Single().ProofImageUrl);

        await s.Env.Data.ActAsNewFarmerAsync();
        await Assert.ThrowsAsync<NotFoundException>(() => s.Env.Mine.ListForMyOrderAsync(order.Id, Token));
    }

    [RealDbFact]
    public async Task The_report_counts_attempts_per_staff_and_failure_reasons()
    {
        await using var session = await RealDb.Session.StartAsync();
        var s = await PrepareAsync(session);
        var order = await ConfirmedOrderAsync(s, 6);
        var delivery = await DispatchedAsync(s, order.Id, order.Items.Single().Id, 6);

        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        var failed = await s.Env.Attempts.StartAsync(delivery.Id, new(), Token);
        await s.Env.Attempts.CompleteAsync(delivery.Id, failed.Id, new CompleteAttemptRequest(FailureReasonCode: "WEATHER"), Token);
        s.Env.Data.ActAsStaff();
        await s.Env.Deliveries.DispatchAsync(delivery.Id, Token);
        s.Env.Data.ActAs(s.Driver.UserId, "DELIVERY_STAFF");
        var ok = await s.Env.Attempts.StartAsync(delivery.Id, new(), Token);
        await s.Env.Attempts.CompleteAsync(delivery.Id, ok.Id, Delivered(ok, 6), Token);

        var today = BusinessCalendar.Today(DateTimeOffset.UtcNow);
        var report = await s.Env.Report.GetAsync(new DeliveryReportRequest { FromDate = today, ToDate = today, GroupBy = "staff" }, Token);
        var row = report.Rows.Single(r => r.Key == s.Driver.UserId.ToString());
        Assert.Equal((s.Driver.Name, 1, 2, 1, 0, 1, 0.5m), (row.Label, row.Deliveries, row.Attempts, row.Successful, row.Partial, row.Failed, row.SuccessRate));
        Assert.Contains(report.FailureReasons, r => r.Code == "WEATHER" && r.Count >= 1);
        Assert.Equal("STAFF", report.GroupBy);

        var byDay = await s.Env.Report.GetAsync(new DeliveryReportRequest { FromDate = today, ToDate = today }, Token);
        Assert.Equal(today.ToString("yyyy-MM-dd"), Assert.Single(byDay.Rows).Key);
    }
}
