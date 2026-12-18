using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Deliveries;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Deliveries.Entities;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Payments.Enums;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Payments;

public sealed record CodRemitLine(Guid CollectionId, decimal Amount);
public sealed record CodRemitRequest(Guid OperationKey, IReadOnlyList<CodRemitLine> Items, string? Note = null);
public sealed record CodCollectionRow(Guid Id, Guid DeliveryId, string DeliveryNumber, Guid DriverUserId,
    string DriverName, decimal Amount, decimal RemittedAmount, DateTimeOffset CollectedAt);
public sealed record CodRemittanceRow(Guid Id, Guid CollectionId, decimal Amount, Guid ReceivedBy,
    string ReceiverName, DateTimeOffset ReceivedAt, string? Note);
public sealed record CodDriverSummary(Guid DriverUserId, string DriverName, decimal AmountToCollect,
    decimal Collected, decimal DirectToStore, decimal CashHeld, decimal Remitted);
public sealed record DeliveryPaymentInfo(string SettlementType, decimal OrderTotal, decimal PaidAmount,
    decimal DeliveryValue, decimal AmountToCollect, decimal CashCollected, decimal CashRemitted, string CodReconciliationStatus = "NOT_COLLECTED");

public sealed class CodRemitValidator : AbstractValidator<CodRemitRequest>
{
    public CodRemitValidator()
    {
        RuleFor(r => r.OperationKey).NotEmpty();
        RuleFor(r => r.Note).MaximumLength(1000);
        RuleFor(r => r.Items).NotEmpty().Must(i => i is null || i.Count <= 200 && i.Select(x => x.CollectionId).Distinct().Count() == i.Count);
        RuleForEach(r => r.Items).ChildRules(i =>
        {
            i.RuleFor(l => l.CollectionId).NotEmpty();
            i.RuleFor(l => l.Amount).GreaterThan(0).Must(v => AgriSage.Domain.Common.CostRounding.IsMoney(v));
        }).When(r => r.Items is not null);
    }
}

public sealed class CodService(IAgriSageDbContext db, IRowLockService locks, DeliveryAccess access,
    IOrderPrepaymentLedger ledger, PaymentAllocator allocator, IDateTimeProvider clock, AuditTrail audit)
{
    // Shared step owned by the attempt transaction, with the order already locked. Partial cash never becomes credit.
    public async Task CollectAsync(Order order, Delivery delivery, DeliveryAttempt attempt,
        decimal cash, decimal deliveredValue, Guid actor, CancellationToken token)
    {
        if (cash < 0 || !AgriSage.Domain.Common.CostRounding.IsMoney(cash)) throw new BusinessRuleException("Invalid COD amount.");
        if (order.SettlementType != SettlementType.Cod)
        {
            if (cash != 0) throw new BusinessRuleException("Only COD deliveries collect cash at the door.");
            return;
        }
        var paid = await ledger.GetPaidAmountAsync(order.Id, token);
        var available = await ledger.GetAvailableAsync(order.Id, token);
        var due = Math.Max(0, Math.Min(deliveredValue - available, order.TotalAmount - paid));
        if (cash > due) throw new BusinessRuleException($"COD cash exceeds the {due:0.##} due for goods actually delivered.");
        if (cash == 0) return;
        var payment = await CashPayments.CreatePaidAsync(db, order.StoreId, PaymentContext.OrderPayment, cash,
            order.FarmerProfileId, order.Id, actor, clock.UtcNow, $"COD {delivery.DeliveryNumber}", token);
        await allocator.AllocateAsync(payment, order, null, actor, token);
        db.CodCollections.Add(new(order.StoreId, delivery.Id, attempt.Id, delivery.AssignedToMemberId!.Value,
            payment.Id, cash, actor, clock.UtcNow));
        audit.Record("COD_COLLECTED", "PAYMENT", payment.Id, order.StoreId,
            newValues: new { delivery.Id, payment.Amount, driverMemberId = delivery.AssignedToMemberId });
    }

    public static async Task<DeliveryPaymentInfo> PaymentInfoAsync(IAgriSageDbContext db, Delivery delivery, CancellationToken token)
    {
        var order = await db.Orders.AsNoTracking().Include(o => o.Items).SingleAsync(o => o.Id == delivery.OrderId, token);
        var paid = await new OrderPrepaymentLedger(db).GetPaidAmountAsync(order.Id, token);
        decimal Value(Delivery d) => d.Items.Where(i => !i.IsDeleted).Sum(i =>
        {
            var line = order.Items.Single(o => o.Id == i.OrderItemId);
            return (i.PlannedBaseQuantity - i.CancelledBaseQuantity) * line.UnitPrice / line.ConversionToBaseSnapshot;
        });
        var value = Value(delivery);
        var notes = await db.Deliveries.AsNoTracking().Include(d => d.Items)
            .Where(d => d.OrderId == order.Id).ToListAsync(token);
        var noteIds = notes.Select(d => d.Id).ToList();
        var cash = await db.CodCollections.AsNoTracking().Where(c => noteIds.Contains(c.DeliveryId))
            .Select(c => new { c.DeliveryId, c.Amount, c.RemittedAmount }).ToListAsync(token);
        // Cash belongs to the trip that collected it, even when trips finish out of creation order.
        // Only verified funds received directly by the store are shared in stable note order.
        decimal CashFor(Delivery d) => cash.Where(c => c.DeliveryId == d.Id).Sum(c => c.Amount);
        var directPaid = Math.Max(0, paid - cash.Sum(c => c.Amount));
        var earlierNeed = notes.Where(d => d.CreatedAt < delivery.CreatedAt
            || d.CreatedAt == delivery.CreatedAt && d.Id.CompareTo(delivery.Id) < 0)
            .Sum(d => Math.Max(0, Value(d) - CashFor(d)));
        var collected = CashFor(delivery);
        var due = order.SettlementType == SettlementType.Cod
            ? Math.Max(0, value - collected - Math.Max(0, directPaid - earlierNeed)) : 0;
        var remitted = cash.Where(c => c.DeliveryId == delivery.Id).Sum(c => c.RemittedAmount);
        var status = collected == 0 ? due > 0 ? "NOT_COLLECTED" : "RECONCILED"
            : remitted >= collected ? "RECONCILED" : remitted > 0 ? "PARTIALLY_RECONCILED" : "PENDING_RECONCILIATION";
        return new(EnumText.Format(order.SettlementType), order.TotalAmount, paid, value, due, collected, remitted, status);
    }

    public async Task<IReadOnlyList<CodCollectionRow>> ListAsync(Guid? driverUserId, CancellationToken token)
    {
        var actor = await access.OperatorAsync(token);
        var query = from c in db.CodCollections.AsNoTracking()
                    join d in db.Deliveries on c.DeliveryId equals d.Id
                    join m in db.StoreMembers on c.DriverMemberId equals m.Id
                    where c.StoreId == actor.StoreId && (driverUserId == null || m.UserId == driverUserId)
                    orderby c.CollectedAt descending
                    select new CodCollectionRow(c.Id, d.Id, d.DeliveryNumber, m.UserId, m.User.FullName,
                        c.Amount, c.RemittedAmount, c.CollectedAt);
        return await query.Take(1000).ToListAsync(token);
    }

    public async Task<IReadOnlyList<CodDriverSummary>> SummaryAsync(CancellationToken token)
    {
        var actor = await access.OperatorAsync(token);
        var deliveries = await db.Deliveries.AsNoTracking().Include(d => d.Items).Include(d => d.AssignedToMember).ThenInclude(m => m!.User)
            .Where(d => d.StoreId == actor.StoreId && d.AssignedToMemberId != null
                && d.Status != AgriSage.Domain.Features.Deliveries.Enums.DeliveryStatus.Cancelled
                && db.Orders.Any(o => o.Id == d.OrderId && o.SettlementType == SettlementType.Cod)).ToListAsync(token);
        var result = new List<CodDriverSummary>();
        foreach (var group in deliveries.GroupBy(d => d.AssignedToMemberId!.Value))
        {
            var first = group.First().AssignedToMember!;
            decimal needed = 0, paid = 0, direct = 0, held = 0, remitted = 0;
            foreach (var delivery in group)
            {
                var info = await PaymentInfoAsync(db, delivery, token);
                needed += info.DeliveryValue; paid += info.DeliveryValue - info.AmountToCollect;
                direct += Math.Max(0, info.DeliveryValue - info.AmountToCollect - info.CashCollected);
                held += info.CashCollected - info.CashRemitted; remitted += info.CashRemitted;
            }
            result.Add(new(first.UserId, first.User.FullName, needed, paid, direct, held, remitted));
        }
        return result;
    }

    public async Task<IReadOnlyList<CodRemittanceRow>> HistoryAsync(CancellationToken token)
    {
        var actor = await access.OperatorAsync(token);
        return await (from r in db.CodRemittances.AsNoTracking()
            join c in db.CodCollections on r.CollectionId equals c.Id
            join u in db.Users on r.ReceivedBy equals u.Id
            where c.StoreId == actor.StoreId orderby r.ReceivedAt descending
            select new CodRemittanceRow(r.Id, c.Id, r.Amount, r.ReceivedBy, u.FullName, r.ReceivedAt, r.Note))
            .Take(1000).ToListAsync(token);
    }

    public async Task RemitAsync(CodRemitRequest request, CancellationToken token)
    {
        var actor = await access.OperatorAsync(token);
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockStoreAsync(actor.StoreId, token);
        var replay = new FinancialWriteReplay<CodRemitRequest>(db, actor.StoreId, actor.UserId, "COD_REMIT", request.OperationKey, request);
        if (await replay.FindAsync(token) is not null) return;
        var ids = request.Items.Select(i => i.CollectionId).ToList();
        var collections = await db.CodCollections.Where(c => c.StoreId == actor.StoreId && ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, token);
        foreach (var line in request.Items)
        {
            if (!collections.TryGetValue(line.CollectionId, out var collection)) throw new NotFoundException("COD collection", line.CollectionId);
            collection.Remit(line.Amount);
            db.CodRemittances.Add(new(collection.Id, actor.UserId, clock.UtcNow, line.Amount, Texts.Clean(request.Note)));
        }
        audit.Record("COD_REMITTED", "STORE", actor.StoreId, actor.StoreId,
            newValues: new { request.Items }, reason: Texts.Clean(request.Note));
        replay.Record(actor.StoreId, clock.UtcNow);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
    }
}
