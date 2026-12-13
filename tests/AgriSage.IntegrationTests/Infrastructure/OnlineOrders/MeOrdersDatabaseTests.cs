using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Tests.TestDoubles;
using AgriSage.Application.Features.Carts;
using AgriSage.Application.Features.Customers;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Notifications;
using AgriSage.Application.Features.Payments;
using AgriSage.Application.Features.Pricing;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Authentication;
using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Services;
using AgriSage.IntegrationTests.Infrastructure.Payments;
using AgriSage.IntegrationTests.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.IntegrationTests.Infrastructure.OnlineOrders;

// FLOW_2 §5 (task F2.3) against PostgreSQL; every session rolls back.
[Collection(RealDb.WalkInPriceListCollection)]
public class MeOrdersDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Env(OnlineOrderTestData data)
    {
        private readonly NpgsqlErrorClassifier _errors = new();
        private readonly DateTimeProvider _clock = new();

        public OnlineOrderTestData Data { get; } = data;

        private AuditTrail Audit => new(Data.Context, Data.User, _clock);

        private RowLockService Locks => new(Data.Context);

        public CartService Carts => new(Data.Context, new CurrentFarmer(Data.Context, Data.User), new PriceResolver(Data.Context),
            Locks, _errors, Data.User, _clock);

        public MyProfileService Profile => new(Data.Context, Data.User, _errors, Locks,
            new UserAddressDefaultSwitcher(Data.Context), new CustomerAddresses(Data.Context));

        public MeOrderService Orders
        {
            get
            {
                var builder = new OrderBuilder(Data.Context, new PriceResolver(Data.Context), Data.User, _clock, Audit, new AgriSage.Application.Features.Credit.CreditEligibilityService(Data.Context, _clock));
                var queries = new OrderQueries(Data.Context);
                return new MeOrderService(Data.Context, new CurrentFarmer(Data.Context, Data.User), builder, queries,
                    new OrderService(Data.Context, builder, queries, Data.User, _clock, _errors, Audit),
                    new OrderCanceller(Data.Context, Locks, new StubOrderSettlementGuard(),
                        new OrderPaymentCancellation(Data.Context, Locks, new FakePaymentGateway(), _clock, Audit)),
                    Locks, _clock, _errors, Audit);
            }
        }

        public PaymentService Payments => new(Data.Context, Locks, new OrderPrepaymentLedger(Data.Context),
            new PaymentAllocator(_clock, new StubCreditReservationAdjuster(), new StubDebtRepaymentPosting()),
            new PaymentQueries(Data.Context), Data.User, _clock, _errors, Audit);
    }

    private static async Task<(Env Env, OnlineOrderTestData.Priced Product, OnlineOrderTestData.Farmer Farmer)> PrepareAsync(
        RealDb.Session session, long stock = 1_000)
    {
        var data = await OnlineOrderTestData.PrepareAsync(session);
        var product = await data.NewProductAsync();
        // Online checkout needs sellable stock (OrderStockCheck).
        if (stock > 0)
        {
            await data.NewLotAsync(product.StoreProductId, $"L-{OnlineOrderTestData.Tag()}", stock, DateOnly.FromDateTime(DateTime.UtcNow).AddYears(1));
        }

        var farmer = await data.ActAsNewFarmerAsync();
        return (new Env(data), product, farmer);
    }

    private static readonly CheckoutRequest Pickup = new("FARMER_WEB", "FULL_PAYMENT", "PICKUP");

    [RealDbFact]
    public async Task Checkout_selected_lines_keeps_unselected_items_in_active_cart()
    {
        await using var session = await RealDb.Session.StartAsync();
        var (env, product, _) = await PrepareAsync(session);
        await env.Carts.AddItemAsync(new(product.StoreProductId, product.BoxId, 2), Token);
        var cart = await env.Carts.AddItemAsync(new(product.StoreProductId, product.BottleId, 3), Token);
        var chosen = cart.Items.Single(i => i.ProductPackagingId == product.BoxId);
        var order = await env.Orders.CheckoutAsync(Pickup with { CartItemIds = [chosen.Id] }, Token);
        Assert.Single(order.Items);
        Assert.Equal(110_000m, order.TotalAmount);
        var remaining = await env.Carts.GetAsync(Token);
        Assert.Equal(product.BottleId, Assert.Single(remaining.Items).ProductPackagingId);
        Assert.Equal(cart.Id, remaining.Id);
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Orders.CheckoutAsync(Pickup with { CartItemIds = [chosen.Id] }, Token));
    }

    [RealDbFact]
    public async Task Checkout_builds_the_order_from_the_cart_and_converts_the_cart_in_one_transaction()
    {
        await using var session = await RealDb.Session.StartAsync();
        var (env, product, farmer) = await PrepareAsync(session);
        var cart = await env.Carts.AddItemAsync(new(product.StoreProductId, product.BoxId, 2), Token);
        await env.Carts.AddItemAsync(new(product.StoreProductId, product.BottleId, 3), Token);
        env.Data.Context.StoreMembers.Add(new StoreMember(env.Data.StoreId, env.Data.Staff.Id));
        await env.Data.Context.SaveChangesAsync(Token);

        var order = await env.Orders.CheckoutAsync(Pickup with { Note = "  Giao buổi sáng " }, Token);

        Assert.Equal("PENDING_CONFIRMATION", order.Status);
        Assert.Equal("FARMER_WEB", order.Source);
        Assert.Equal("REGISTERED", order.CustomerType);
        Assert.Equal(farmer.ProfileId, order.FarmerProfileId);
        Assert.Equal(farmer.Name, order.CustomerName);
        Assert.Equal(farmer.Phone, order.CustomerPhone);
        Assert.Equal(env.Data.WalkInListId, order.PriceListId);
        Assert.Equal(farmer.UserId, order.CreatedBy);
        Assert.Equal("Giao buổi sáng", order.Note);
        Assert.Equal(2, order.Items.Count);
        Assert.Equal(2 * 55_000m + 3 * 10_000m, order.TotalAmount);

        var converted = await env.Data.Context.Carts.AsNoTracking().SingleAsync(c => c.Id == cart.Id, Token);
        Assert.Equal(CartStatus.Converted, converted.Status);
        Assert.Equal(order.Id, converted.ConvertedOrderId);
        Assert.Null((await env.Carts.GetAsync(Token)).Id); // the next item starts a new cart

        var log = await env.Data.Context.AuditLogs.SingleAsync(a => a.Action == "ORDER_PLACED" && a.EntityId == order.Id, Token);
        Assert.Equal(farmer.UserId, log.ActorUserId);
        Assert.Equal(env.Data.StoreId, log.StoreId);
        var pending = await env.Data.Context.NotificationOutbox.SingleAsync(o => o.AuditLogId == log.Id, Token);
        var dispatcher = new NotificationDispatcher(env.Data.Context, new NotificationOutboxLock(env.Data.Context),
            new NotificationWriter(env.Data.Context), new DateTimeProvider());
        await dispatcher.DispatchAsync(pending.Id, Token);
        await dispatcher.DispatchAsync(pending.Id, Token);
        var notice = await env.Data.Context.Notifications.SingleAsync(n => n.DeduplicationKey == $"audit:{log.Id:N}", Token);
        Assert.Equal(env.Data.Staff.Id, notice.UserId);
        Assert.Equal("ORDER_PLACED", notice.NotificationType);
        Assert.Equal("Đơn hàng mới chờ xác nhận", notice.Title);
        Assert.NotNull(pending.ProcessedAt);
        Assert.False(await env.Data.Context.Notifications.AnyAsync(n => n.UserId == farmer.UserId, Token));
        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Orders.CheckoutAsync(Pickup, Token));
        Assert.Equal(1, await env.Data.Context.AuditLogs.CountAsync(a => a.Action == "ORDER_PLACED" && a.EntityId == order.Id, Token));
    }

    [RealDbFact]
    public async Task Delivery_copies_an_own_saved_address_or_takes_a_typed_one()
    {
        await using var session = await RealDb.Session.StartAsync();
        var (env, product, _) = await PrepareAsync(session);
        var address = await env.Profile.CreateAddressAsync(
            new AddressRequest("Nguyen Van A", "0901234567", "Ap 3", "Can Tho", "FARM", "Tan Phu", "Cai Rang"), Token);

        await env.Carts.AddItemAsync(new(product.StoreProductId, product.BoxId, 1), Token);
        var saved = await env.Orders.CheckoutAsync(new("FARMER_MOBILE", "FULL_PAYMENT", "DELIVERY", AddressId: address.Id), Token);
        Assert.Equal("FARMER_MOBILE", saved.Source);
        Assert.Equal("Ap 3", saved.DeliveryAddress!.AddressLine);
        Assert.Equal("Cai Rang", saved.DeliveryAddress.District);

        await env.Carts.AddItemAsync(new(product.StoreProductId, product.BoxId, 1), Token);
        var typed = await env.Orders.CheckoutAsync(
            new("FARMER_WEB", "FULL_PAYMENT", "DELIVERY", DeliveryAddress: new("Tran B", "+84 912 345 678", "Ap 5", "Hau Giang")), Token);
        Assert.Equal("0912345678", typed.DeliveryAddress!.RecipientPhone);

        // Someone else's saved address is refused and nothing is saved: the cart stays ACTIVE.
        await ActAsAnotherFarmerWithACartAsync(env, product);
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            env.Orders.CheckoutAsync(new("FARMER_WEB", "FULL_PAYMENT", "DELIVERY", AddressId: address.Id), Token));
        Assert.NotNull((await env.Carts.GetAsync(Token)).Id);
    }

    private static async Task ActAsAnotherFarmerWithACartAsync(Env env, OnlineOrderTestData.Priced product)
    {
        await env.Data.ActAsNewFarmerAsync();
        await env.Carts.AddItemAsync(new(product.StoreProductId, product.BoxId, 1), Token);
    }

    [RealDbFact]
    public async Task An_empty_cart_or_a_line_that_can_no_longer_be_ordered_fails_and_saves_nothing()
    {
        await using var session = await RealDb.Session.StartAsync();
        var (env, product, farmer) = await PrepareAsync(session);

        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Orders.CheckoutAsync(Pickup, Token));

        var cart = await env.Carts.AddItemAsync(new(product.StoreProductId, product.BoxId, 1), Token);
        env.Data.ActAsStaff();
        await env.Data.StoreProducts.SetSellableAsync(product.StoreProductId, false, Token);
        env.Data.ActAs(farmer.UserId, "FARMER");

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => env.Orders.CheckoutAsync(Pickup, Token));
        Assert.Contains("items[0]", error.Errors!.Keys);
        Assert.Equal(CartStatus.Active, (await env.Data.Context.Carts.AsNoTracking().SingleAsync(c => c.Id == cart.Id, Token)).Status);
        Assert.False(await env.Data.Context.Orders.AsNoTracking().AnyAsync(o => o.FarmerProfileId == farmer.ProfileId, Token));
        Assert.False(await env.Data.Context.AuditLogs.AnyAsync(a => a.Action == "ORDER_PLACED" && a.ActorUserId == farmer.UserId, Token));
    }

    [RealDbFact]
    public async Task A_farmer_lists_and_reads_only_their_own_orders()
    {
        await using var session = await RealDb.Session.StartAsync();
        var (env, product, _) = await PrepareAsync(session);
        await env.Carts.AddItemAsync(new(product.StoreProductId, product.BoxId, 1), Token);
        var mine = await env.Orders.CheckoutAsync(Pickup, Token);

        var page = await env.Orders.ListAsync(new MyOrderListRequest(), Token);
        Assert.Equal(mine.Id, Assert.Single(page.Items).Id);
        Assert.Empty((await env.Orders.ListAsync(new MyOrderListRequest { Status = "CANCELLED" }, Token)).Items);
        Assert.Equal(mine.OrderNumber, (await env.Orders.GetAsync(mine.Id, Token)).OrderNumber);

        await env.Data.ActAsNewFarmerAsync();
        Assert.Empty((await env.Orders.ListAsync(new MyOrderListRequest(), Token)).Items);
        await Assert.ThrowsAsync<NotFoundException>(() => env.Orders.GetAsync(mine.Id, Token));
        await Assert.ThrowsAsync<NotFoundException>(() => env.Orders.CancelAsync(mine.Id, new(), Token));
    }

    [RealDbFact]
    public async Task Cancel_only_while_pending_and_a_paid_payment_gets_a_refund_request()
    {
        await using var session = await RealDb.Session.StartAsync();
        var (env, product, farmer) = await PrepareAsync(session);
        await env.Carts.AddItemAsync(new(product.StoreProductId, product.BoxId, 2), Token);
        var order = await env.Orders.CheckoutAsync(Pickup, Token);

        // The store takes a cash prepayment for the online order.
        env.Data.ActAsStaff();
        await env.Payments.ReceiveCashAsync(new CashPaymentRequest("ORDER_PAYMENT", 110_000m, order.Id), Token);
        env.Data.ActAs(farmer.UserId, "FARMER");

        var cancelled = await env.Orders.CancelAsync(order.Id, new(), Token);
        Assert.Equal("CANCELLED", cancelled.Status);
        Assert.Equal(MeOrderService.DefaultCancelReason, cancelled.CancelReason);
        Assert.Equal(farmer.UserId, cancelled.CancelledBy);
        var refund = await env.Data.Context.Refunds.AsNoTracking().SingleAsync(r => r.OrderId == order.Id, Token);
        Assert.Equal(110_000m, refund.Amount);

        await Assert.ThrowsAsync<BusinessRuleException>(() => env.Orders.CancelAsync(order.Id, new("again"), Token));
    }

    [RealDbFact]
    public async Task Farmer_cancellation_persists_its_event_and_notifies_active_owner_and_sales_once()
    {
        await using var session = await RealDb.Session.StartAsync();
        var (env, product, farmer) = await PrepareAsync(session);
        var owner = await env.Data.NewMemberAsync(RoleCode.StoreOwner);
        var sales = await env.Data.NewMemberAsync(RoleCode.SalesStaff);
        await env.Carts.AddItemAsync(new(product.StoreProductId, product.BoxId, 1), Token);
        var order = await env.Orders.CheckoutAsync(Pickup, Token);

        var cancelled = await env.Orders.CancelAsync(order.Id, new("Người dùng hủy"), Token);
        Assert.Equal("CANCELLED", cancelled.Status);

        // A fresh context must see both the persisted cancellation and its pending notification event.
        await using var reader = session.NewContext();
        var persisted = await reader.Orders.AsNoTracking().SingleAsync(o => o.Id == order.Id, Token);
        Assert.Equal(OrderStatus.Cancelled, persisted.Status);
        Assert.Equal(farmer.UserId, persisted.CancelledBy);
        var log = await reader.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.Action == "ORDER_CANCELLED" && a.EntityId == order.Id, Token);
        Assert.Equal(farmer.UserId, log.ActorUserId);
        Assert.Equal(env.Data.StoreId, log.StoreId);
        Assert.Equal("Người dùng hủy", log.Reason);
        var pending = await reader.NotificationOutbox.AsNoTracking().SingleAsync(o => o.AuditLogId == log.Id, Token);
        Assert.Null(pending.ProcessedAt);
        var key = $"audit:{log.Id:N}";
        Assert.False(await reader.Notifications.AnyAsync(n => n.DeduplicationKey == key, Token));

        var clock = new DateTimeProvider();
        var dispatcher = new NotificationDispatcher(reader, new NotificationOutboxLock(reader),
            new NotificationWriter(reader), clock);
        await dispatcher.DispatchAsync(pending.Id, Token);
        await dispatcher.DispatchAsync(pending.Id, Token);
        Assert.NotNull((await reader.NotificationOutbox.AsNoTracking().SingleAsync(o => o.Id == pending.Id, Token)).ProcessedAt);

        foreach (var recipient in new[] { (owner.UserId, Role: "STORE_OWNER"), (sales.UserId, Role: "SALES_STAFF") })
        {
            env.Data.ActAs(recipient.UserId, recipient.Role);
            var service = new NotificationService(reader, env.Data.User, clock, new AuthSecurityLock(reader));
            var notice = Assert.Single((await service.ListAsync(new NotificationListRequest(), Token)).Items);
            Assert.Equal("ORDER_STATUS_CHANGED", notice.NotificationType);
            Assert.Equal("Đơn hàng đã được hủy", notice.Title);
            Assert.Equal("UNREAD", notice.Status);
            Assert.Equal(order.Id, notice.Data!.Value.GetProperty("orderId").GetGuid());
            Assert.Equal(1, (await service.UnreadCountAsync(Token)).Count);
            Assert.Equal(1, await reader.Notifications.CountAsync(n => n.UserId == recipient.UserId
                && n.DeduplicationKey == key, Token));
        }
    }

    // 2026-12-06: an online order is paid before the store confirms it, so checkout refuses what the stock cannot cover.
    [RealDbFact]
    public async Task Checkout_refuses_a_line_the_sellable_stock_cannot_cover_and_keeps_the_cart()
    {
        await using var session = await RealDb.Session.StartAsync();
        var (env, product, farmer) = await PrepareAsync(session, stock: 0);
        var empty = await env.Data.NewProductAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var lot = await env.Data.NewLotAsync(product.StoreProductId, $"L-{OnlineOrderTestData.Tag()}", 12, today.AddYears(1));
        var depleted = await env.Data.NewLotAsync(empty.StoreProductId, $"L-{OnlineOrderTestData.Tag()}", 1, today.AddYears(1));
        await env.Carts.AddItemAsync(new(product.StoreProductId, product.BoxId, 2), Token);
        await env.Carts.AddItemAsync(new(empty.StoreProductId, empty.BottleId, 1), Token);

        // The cart was buyable when added; other orders now hold four bottles and the other product's last unit.
        lot.Reserve(4, today);
        depleted.Reserve(1, today);
        await env.Data.Context.SaveChangesAsync(Token);

        var refused = await Assert.ThrowsAsync<BusinessRuleException>(() => env.Orders.CheckoutAsync(Pickup, Token));

        Assert.StartsWith("Cửa hàng không đủ hàng cho 2 dòng", refused.Message);
        Assert.EndsWith(OrderStockCheck.CheckoutAdvice, refused.Message);
        Assert.Contains("chỉ còn đủ 1 ", Assert.Single(refused.Errors!["items[0]"]));
        Assert.EndsWith("Quy cách này hiện đã hết hàng sẵn bán.", Assert.Single(refused.Errors!["items[1]"]));
        env.Data.Context.ChangeTracker.Clear();
        var cart = await env.Carts.GetAsync(Token);
        Assert.Equal(2, cart.Items.Count);
        Assert.False(await env.Data.Context.Orders.AnyAsync(o => o.FarmerProfileId == farmer.ProfileId, Token));

        // Fewer boxes fit the stock: the same cart then checks out.
        await env.Carts.RemoveItemAsync(cart.Items[1].Id, Token);
        await env.Carts.UpdateItemAsync(cart.Items[0].Id, new(1), Token);
        var order = await env.Orders.CheckoutAsync(Pickup, Token);
        Assert.Equal("PENDING_CONFIRMATION", order.Status);
    }

    [RealDbFact]
    public async Task The_cart_shows_the_stock_status_of_each_line_the_way_checkout_checks_it()
    {
        await using var session = await RealDb.Session.StartAsync();
        var (env, product, _) = await PrepareAsync(session, stock: 0);
        var other = await env.Data.NewProductAsync();
        var expiry = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(1);
        var lot = await env.Data.NewLotAsync(product.StoreProductId, $"L-{OnlineOrderTestData.Tag()}", 9, expiry);
        var otherLot = await env.Data.NewLotAsync(other.StoreProductId, $"L-{OnlineOrderTestData.Tag()}", 36, expiry);

        var cart = await env.Carts.AddItemAsync(new(product.StoreProductId, product.BoxId, 1), Token);
        Assert.Equal(("ENOUGH", (string?)null), (cart.Items[0].StockStatus, cart.Items[0].StockNote));

        await env.Carts.AddItemAsync(new(product.StoreProductId, product.BottleId, 3), Token);
        await env.Carts.AddItemAsync(new(other.StoreProductId, other.BoxId, 6), Token);
        // Stock changes after adding: box (6) + 3 bottles now share only 8; the other product has only 5 boxes.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        lot.Reserve(1, today);
        otherLot.Reserve(6, today);
        await env.Data.Context.SaveChangesAsync(Token);
        cart = await env.Carts.GetAsync(Token);
        Assert.All(cart.Items.Where(i => i.StoreProductId == product.StoreProductId), line => Assert.Equal("NOT_ENOUGH", line.StockStatus));
        Assert.All(cart.Items.Where(i => i.StoreProductId == product.StoreProductId), line => Assert.StartsWith("Các quy cách của sản phẩm này", line.StockNote));

        var short_ = cart.Items.Single(l => l.StoreProductId == other.StoreProductId);
        Assert.Equal("NOT_ENOUGH", short_.StockStatus);
        Assert.Equal($"Cửa hàng chỉ còn đủ 5 {short_.PackagingName}.", short_.StockNote);
        Assert.True(short_.IsAvailable);
    }
}
