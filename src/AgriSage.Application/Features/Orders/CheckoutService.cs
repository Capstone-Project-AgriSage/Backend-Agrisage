using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Payments;
using AgriSage.Application.Features.Permissions;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Payments.Enums;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Orders;

public sealed record PosCheckoutRequest(CreateCounterOrderRequest Order, Guid OperationKey,
    bool CollectCash = false, bool HandOver = false, bool Defer = false);
public sealed record FinishCheckoutRequest(bool CollectCash = false, bool HandOver = false);

public sealed class PosCheckoutRequestValidator : AbstractValidator<PosCheckoutRequest>
{
    public PosCheckoutRequestValidator()
    {
        RuleFor(r => r.OperationKey).NotEmpty();
        RuleFor(r => r.Order).NotNull().SetValidator(new CreateCounterOrderRequestValidator());
        RuleFor(r => r).Must(r => !r.Defer || (!r.CollectCash && !r.HandOver))
            .WithMessage("A deferred order cannot collect cash or hand over goods.");
    }
}

// The transaction owner for POS checkout. Steps never save independently. Retrying finish resumes the SAME order;
// verified gateway money remains recorded even when confirmation must be retried after a stock shortage.
public sealed class CheckoutService(IAgriSageDbContext db, IRowLockService locks, OrderBuilder builder,
    OrderConfirmer confirmer, FulfillmentPostingService posting, PaymentAllocator allocator,
    IOrderPrepaymentLedger ledger, OrderQueries queries, ICurrentUserService user, IDateTimeProvider clock,
    IPermissionEvaluator permissions, AuditTrail audit)
{
    public async Task<OrderResponse> CheckoutAsync(PosCheckoutRequest request, CancellationToken token)
    {
        await RequireAsync("ORDERS.CREATE", token);
        if (!request.Defer) await RequireAsync("COUNTER_SALES.SELL", token);
        var actor = user.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        var store = await ActiveStore.GetIdAsync(db, token);
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var replay = new FinancialWriteReplay<PosCheckoutRequest>(db, store, actor, "POS_CHECKOUT", request.OperationKey, request);
        if (await replay.FindAsync(token) is { } previous) return await queries.GetAsync(previous.ResultId, token);
        var r = request.Order;
        if (!EnumText.TryParse<CustomerType>(r.CustomerType, out var customer)
            || !EnumText.TryParse<SettlementType>(r.SettlementType, out var settlement)
            || !EnumText.TryParse<FulfillmentType>(r.FulfillmentType, out var fulfillment))
            throw new BusinessRuleException("Unknown checkout options.");
        var order = await builder.BuildAsync(new OrderDraft(OrderSource.Counter, customer, settlement, fulfillment,
            r.Items, r.FarmerProfileId, r.CustomerName, r.CustomerPhone, r.AddressId, r.DeliveryAddress, r.Note,
            AllowPriceOverride: true, CreditPlan: r.CreditPlan, OverdueCreditReason: r.OverdueCreditReason), token);
        db.Orders.Add(order);
        builder.RecordPriceOverrides(order);
        audit.Record("ORDER_CREATED", "ORDER", order.Id, store, newValues: new { order.OrderNumber });
        if (!request.Defer) await FinishCoreAsync(order, request.CollectCash, request.HandOver, actor, token);
        replay.Record(order.Id, clock.UtcNow);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await queries.GetAsync(order.Id, token);
    }

    public async Task<OrderResponse> FinishAsync(Guid id, FinishCheckoutRequest request, CancellationToken token)
    {
        var actor = user.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        var store = await ActiveStore.GetIdAsync(db, token);
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        await locks.LockOrderAsync(id, token);
        var order = await db.Orders.Include(o => o.Items).SingleOrDefaultAsync(o => o.Id == id && o.StoreId == store, token)
            ?? throw new NotFoundException("Order", id);
        if (order.Status != OrderStatus.Completed)
            await FinishCoreAsync(order, request.CollectCash, request.HandOver, actor, token);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await queries.GetAsync(id, token);
    }

    private async Task FinishCoreAsync(Order order, bool cash, bool handOver, Guid actor, CancellationToken token)
    {
        if (order.Status is OrderStatus.Cancelled or OrderStatus.PartiallyCancelled)
            throw new BusinessRuleException("A cancelled order cannot be checked out.");
        if (handOver && order.FulfillmentType != FulfillmentType.Pickup)
            throw new BusinessRuleException("Delivery goods must be handed over through a delivery note.");
        if (cash)
        {
            await RequireAsync("PAYMENTS.RECEIVE_CASH", token);
            if (order.SettlementType != SettlementType.FullPayment)
                throw new BusinessRuleException("Use the collection workflow for COD and the repayment workflow for credit.");
            var remaining = order.TotalAmount - await ledger.GetPaidAmountAsync(order.Id, token);
            if (remaining > 0)
            {
                var payment = await CashPayments.CreatePaidAsync(db, order.StoreId, PaymentContext.OrderPayment,
                    remaining, order.FarmerProfileId, order.Id, actor, clock.UtcNow, null, token);
                await allocator.AllocateAsync(payment, order, null, actor, token);
                audit.Record("PAYMENT_RECEIVED", "PAYMENT", payment.Id, order.StoreId,
                    newValues: new { payment.PaymentNumber, payment.Amount, payment.OrderId, method = "CASH" });
            }
        }
        if (order.Status == OrderStatus.PendingConfirmation)
        {
            await RequireAsync("ORDERS.CONFIRM", token);
            await confirmer.ConfirmCoreAsync(order, null, token);
        }
        if (order.FulfillmentType == FulfillmentType.Delivery && order.Status == OrderStatus.Confirmed)
            order.StartPreparing();
        if (handOver)
        {
            await RequireAsync("ORDERS.PICKUP", token);
            var reservation = db.InventoryReservations.Local.FirstOrDefault(r => r.OrderId == order.Id && r.RemainingQuantity > 0)
                ?? await db.InventoryReservations.Include(r => r.Items).SingleOrDefaultAsync(r => r.OrderId == order.Id
                    && r.Items.Any(i => i.BaseQuantityReserved > i.BaseQuantityConsumed + i.BaseQuantityReleased), token)
                ?? throw new BusinessRuleException("No stock reservation remains for pickup.");
            await posting.PostAsync(order, reservation.Items.Where(i => !i.IsDeleted && i.RemainingQuantity > 0)
                .Select(i => new FulfillmentLine(i.OrderItemId, i.InventoryLotId, i.RemainingQuantity)).ToList(),
                FulfillmentSource.Pickup, null, null, actor, clock.UtcNow, token);
        }
    }

    private async Task RequireAsync(string code, CancellationToken token)
    {
        if (!await permissions.HasAsync(code, token)) throw new ForbiddenException($"Permission {code} is required.");
    }
}
