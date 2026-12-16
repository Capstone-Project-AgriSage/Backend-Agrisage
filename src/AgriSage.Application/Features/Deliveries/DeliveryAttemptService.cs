using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Orders;
using AgriSage.Domain.Features.Deliveries.Entities;
using AgriSage.Domain.Features.Deliveries.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Deliveries;

// FLOW_2 §8 (task F2.6): delivery attempts. The assigned DELIVERY_STAFF member or Operate staff start and complete them;
// only Operate cancels one. Completing an attempt that delivered something is one transaction (the "attempt completer"):
//   Delivery.CompleteAttempt → L1's FulfillmentPostingService (SALE movement from the reserved lots, reservation consumed,
//   order items and status, IFulfillmentFinancialPosting) → the movement linked to the attempt → one SaveChanges.
// A failed attempt posts nothing: no stock movement, no debt; the delivery goes RETRY_PENDING.
public sealed class DeliveryAttemptService(
    IAgriSageDbContext context,
    DeliveryAccess access,
    DeliveryQueries queries,
    DeliveryProofUrls proofUrls,
    FulfillmentPostingService posting,
    IRowLockService locks,
    IDateTimeProvider clock,
    AuditTrail audit,
    AgriSage.Application.Features.Exchanges.ExchangeCashHandover cashHandover,
    AgriSage.Application.Features.Exchanges.ExchangeOneTrip oneTrip,
    AgriSage.Application.Features.Payments.CodService? cod = null) : IDeliveryAttemptService
{
    public async Task<DeliveryAttemptResponse> StartAsync(Guid deliveryId, StartAttemptRequest request, CancellationToken cancellationToken)
    {
        var actor = await access.ActorAsync(cancellationToken);

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        var delivery = await LockAndLoadAsync(actor, deliveryId, cancellationToken);
        if (await context.SalesExchanges.AnyAsync(e => e.ReplacementOrderId == delivery.OrderId && e.OneTrip
            && e.Status == AgriSage.Domain.Features.Exchanges.Entities.ExchangeStatus.Rejected, cancellationToken))
            throw new BusinessRuleException("The exchange was refused; return the goods to the store.");
        var memberId = await access.MemberIdAsync(actor, cancellationToken);

        // No items = everything still undelivered on the delivery.
        var attempted = request.Items is null
            ? delivery.Items.Where(i => !i.IsDeleted).SelectMany(i => i.LotAllocations)
                .Where(a => !a.IsDeleted && a.UndeliveredQuantity > 0)
                .ToDictionary(a => a.Id, a => a.UndeliveredQuantity)
            : request.Items.ToDictionary(i => i.AllocationId, i => i.AttemptedBaseQuantity);

        var existing = delivery.Attempts.SingleOrDefault(a => a.Status == DeliveryAttemptStatus.InProgress);
        if (existing is not null && request.Items is null)
            return (await queries.AttemptsAsync(deliveryId, cancellationToken)).Single(a => a.Id == existing.Id);
        var attempt = delivery.StartAttempt(memberId, clock.UtcNow, attempted);
        audit.Record("DELIVERY_ATTEMPT_STARTED", "DELIVERY", delivery.Id, delivery.StoreId, null,
            new { attempt.AttemptNumber, items = attempted.Count });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return (await queries.AttemptsAsync(deliveryId, cancellationToken)).Single(a => a.Id == attempt.Id);
    }

    public async Task<DeliveryResponse> CompleteAsync(
        Guid deliveryId, Guid attemptId, CompleteAttemptRequest request, CancellationToken cancellationToken)
    {
        var actor = await access.ActorAsync(cancellationToken);
        var now = clock.UtcNow;
        var proof = proofUrls.Accept(request.ProofImageUrl, "proofImageUrl");
        var delivered = (request.Items ?? []).ToDictionary(i => i.AllocationId, i => i.DeliveredBaseQuantity);
        var total = delivered.Values.Sum();
        if (total > 0 && (proof is null || Texts.Clean(request.ReceiverName) is null))
        {
            throw new BusinessRuleException("Goods were handed over: the receiver's name and a proof photo are required.");
        }

        if (total == 0 && Texts.Clean(request.FailureReasonCode) is null)
        {
            throw new BusinessRuleException("Nothing was delivered: give the failure reason.");
        }

        if (total == 0 && request.CodCashCollected != 0) throw new BusinessRuleException("No goods delivered; no COD can be collected.");
        var refused = total == 0 && string.Equals(Texts.Clean(request.FailureReasonCode),
            AgriSage.Application.Features.Exchanges.ExchangeOneTrip.RefusedReasonCode, StringComparison.OrdinalIgnoreCase);

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        var orderId = await access.Scope(actor).AsNoTracking().Where(d => d.Id == deliveryId).Select(d => (Guid?)d.OrderId)
                .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Delivery", deliveryId);
        await locks.LockOrderAsync(orderId, cancellationToken);
        var delivery = await LockAndLoadAsync(actor, deliveryId, cancellationToken);
        var attempt = delivery.Attempts.FirstOrDefault(a => a.Id == attemptId && !a.IsDeleted)
            ?? throw new NotFoundException("Delivery attempt", attemptId);
        if (attempt.Status != DeliveryAttemptStatus.InProgress)
            return await queries.GetAsync(deliveryId, cancellationToken); // response lost: never post/collect twice
        var openIncidents = await context.DeliveryIncidents.AsNoTracking()
            .Where(i => i.DeliveryId == deliveryId && i.Status == DeliveryIncidentStatus.Open)
            .Select(i => new { i.IncidentType, i.DeliveryItemLotAllocationId, i.AffectedBaseQuantity })
            .ToListAsync(cancellationToken);

        // Goods reported damaged (open incident) cannot be handed over as well.
        foreach (var (allocationId, quantity) in delivered.Where(d => d.Value > 0))
        {
            var damaged = openIncidents.Where(i => i.DeliveryItemLotAllocationId == allocationId).Sum(i => i.AffectedBaseQuantity ?? 0);
            var undelivered = delivery.Items.SelectMany(i => i.LotAllocations).FirstOrDefault(a => a.Id == allocationId)?.UndeliveredQuantity ?? 0;
            if (damaged > 0 && quantity > undelivered - damaged)
            {
                throw new BusinessRuleException(
                    $"{damaged} base units of that lot are reported damaged (open incident); at most {Math.Max(0, undelivered - damaged)} can be handed over.");
            }
        }

        // One-trip exchange at home (EXCHANGES.md, 2026-12-07): the delivery of the replacement is also the exchange. The
        // staff member who checked the old goods on the video call is named; the new goods go all at once or not at all.
        var exchange = await oneTrip.ForReplacementAsync(orderId, cancellationToken);
        Guid? decidedBy = null;
        string? signature = null;
        string? refusalProof = null;
        if (exchange is null && refused)
        {
            throw new BusinessRuleException("EXCHANGE_REFUSED is only for the delivery of an exchange at home.");
        }

        if (exchange is not null && (total > 0 || refused))
        {
            decidedBy = await oneTrip.DeciderAsync(request.ExchangeDecidedBy, delivery.StoreId, cancellationToken);
            if (total > 0)
            {
                var undelivered = delivery.Items.Where(i => !i.IsDeleted).SelectMany(i => i.LotAllocations).Where(a => !a.IsDeleted)
                    .ToDictionary(a => a.Id, a => a.UndeliveredQuantity);
                if (undelivered.Any(a => a.Value > 0 && delivered.GetValueOrDefault(a.Key) != a.Value))
                {
                    throw new BusinessRuleException("An exchange hands over all the new goods at once, or records EXCHANGE_REFUSED.");
                }

                signature = oneTrip.RequireCashHandover(exchange, request.CashHandedOver, request.SignatureImageUrl);
            }
            else
            {
                refusalProof = proofUrls.Accept(request.ProofImageUrl, "proofImageUrl");
                if (refusalProof is null || Texts.Clean(request.Note) is null)
                {
                    throw new BusinessRuleException("The exchange was refused at the door: write why and attach a photo of the old goods.",
                        new Dictionary<string, string[]>
                        {
                            [refusalProof is null ? "proofImageUrl" : "note"] =
                                [refusalProof is null ? "Attach a photo of the old goods." : "Write why the old goods were not accepted."],
                        });
                }
            }
        }
        else
        {
            // The replacement of a two-trip AT_HOME exchange may carry a cash refund: handed over (with the recipient's
            // signature) when goods are delivered, in this transaction (EXCHANGES.md, exchange at home).
            await cashHandover.HandOverIfDueAsync(orderId, delivery.DeliveryNumber, total > 0, request.CashHandedOver,
                request.SignatureImageUrl, actor.UserId, now, cancellationToken);
        }

        delivery.CompleteAttempt(attemptId, now, delivered, Texts.Clean(request.ReceiverName), proof,
            Texts.Clean(request.FailureReasonCode)?.ToUpperInvariant(), Texts.Clean(request.Note));

        string? movementNumber = null;
        var remainderCancelled = false;
        if (total > 0)
        {
            var allocations = delivery.Items.Where(i => !i.IsDeleted)
                .SelectMany(i => i.LotAllocations.Select(a => (Allocation: a, Item: i)))
                .ToDictionary(x => x.Allocation.Id);
            var order = await context.Orders.Include(o => o.Items).FirstAsync(o => o.Id == orderId, cancellationToken);
            var lines = delivered.Where(d => d.Value > 0)
                .Select(d => new FulfillmentLine(allocations[d.Key].Item.OrderItemId, allocations[d.Key].Allocation.InventoryLotId, d.Value))
                .ToList();

            var value = lines.GroupBy(l => l.OrderItemId).Sum(g =>
            {
                var item = order.Items.Single(i => i.Id == g.Key);
                return AgriSage.Domain.Common.CostRounding.RoundMoney(g.Sum(l => l.BaseQuantity) * item.UnitPrice / item.ConversionToBaseSnapshot);
            });
            if (cod is not null) await cod.CollectAsync(order, delivery, attempt, request.CodCashCollected, value, actor.UserId, cancellationToken);
            else if (request.CodCashCollected != 0) throw new BusinessRuleException("COD collection is unavailable.");

            var result = delivery.IssueStockMovementId is { } issued
                ? await posting.RecordIssuedDeliveryAsync(order, lines, delivery.Id, attempt.Id, issued, actor.UserId, now, cancellationToken)
                : await posting.PostAsync(order, lines, FulfillmentSource.Delivery, delivery.Id, attempt.Id, actor.UserId, now, cancellationToken);
            delivery.LinkSaleStockMovement(attempt.Id, result.Movement.Id);
            movementNumber = result.Movement.MovementNumber;
            remainderCancelled = result.RemainderCancelled;
            // Goods never issued to a driver (old notes) have nothing to bring back: the note ends with the order.
            if (remainderCancelled && delivery.IssueStockMovementId is null && delivery.RemainingBaseQuantity > 0)
                delivery.Cancel(actor.UserId, now, FulfillmentPostingService.ReceivedOnceReason);
            if (order.SettlementType == AgriSage.Domain.Features.Orders.Enums.SettlementType.Cod)
            {
                var ledger = new AgriSage.Application.Features.Payments.OrderPrepaymentLedger(context);
                var fulfilledValue = order.Items.Where(i => !i.IsDeleted).Sum(i => i.FulfilledBaseQuantity * i.UnitPrice / i.ConversionToBaseSnapshot);
                var missing = fulfilledValue - await ledger.GetPaidAmountAsync(order.Id, cancellationToken);
                if (missing > 0)
                {
                    var incident = new DeliveryIncident(delivery.Id, DeliveryIncidentType.Other,
                        $"COD chưa thu đủ: còn {missing:0.##} đ cho hàng đã giao. Cửa hàng phải xác minh và xử lý thanh toán; không chuyển thành mua chịu.",
                        actor.UserId, now, attempt.Id);
                    context.DeliveryIncidents.Add(incident);
                    audit.Record("DELIVERY_INCIDENT_REPORTED", "DELIVERY", delivery.Id, delivery.StoreId,
                        newValues: new { incident.Id, incidentType = "OTHER", codShortfall = missing, automatic = true });
                }
            }
            if (exchange is not null)
            {
                await oneTrip.SettleAtDoorAsync(exchange, attempt.AttemptedByMemberId, proof!, decidedBy!.Value, signature,
                    delivery.DeliveryNumber, actor.UserId, cancellationToken);
            }
        }

        audit.Record("DELIVERY_ATTEMPT_COMPLETED", "DELIVERY", delivery.Id, delivery.StoreId, null,
            new
            {
                attempt.AttemptNumber, status = EnumText.Format(attempt.Status), delivered = total, movement = movementNumber,
                delivery = EnumText.Format(delivery.Status), remainderCancelled
            });
        if (exchange is not null && refused)
        {
            // Nothing is exchanged: the note ends here, the replacement order and the exchange are cancelled.
            var reason = Texts.Clean(request.Note)!;
            var before = delivery.Status;
            var awaitingReturn = delivery.IssueStockMovementId is not null && delivery.StockReturnedAt is null;
            if (!awaitingReturn)
            {
                delivery.Cancel(actor.UserId, now, "Không đổi hàng: " + reason);
                audit.Record("DELIVERY_CANCELLED", "DELIVERY", delivery.Id, delivery.StoreId,
                    new { status = EnumText.Format(before) }, new { status = EnumText.Format(delivery.Status) }, reason);
            }
            await oneTrip.RefuseAtDoorAsync(exchange, decidedBy!.Value, reason, refusalProof!, actor.UserId, cancellationToken, awaitingReturn);
        }
        else
        {
            OpenIncidentIfDecisionNeeded(delivery, attempt, openIncidents.Select(i => i.IncidentType).ToHashSet(), actor.UserId, now);
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await queries.GetAsync(deliveryId, cancellationToken);
    }

    public async Task<DeliveryResponse> CancelAsync(Guid deliveryId, Guid attemptId, CancelAttemptRequest request, CancellationToken cancellationToken)
    {
        var actor = await access.OperatorAsync(cancellationToken);

        await using var transaction = await context.BeginTransactionAsync(cancellationToken);
        var delivery = await LockAndLoadAsync(actor, deliveryId, cancellationToken);
        var attempt = delivery.Attempts.FirstOrDefault(a => a.Id == attemptId && !a.IsDeleted)
            ?? throw new NotFoundException("Delivery attempt", attemptId);

        delivery.CancelAttempt(attemptId);
        audit.Record("DELIVERY_ATTEMPT_CANCELLED", "DELIVERY", delivery.Id, delivery.StoreId, null,
            new { attempt.AttemptNumber }, request.Reason.Trim());
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await queries.GetAsync(deliveryId, cancellationToken);
    }

    public async Task<IReadOnlyList<DeliveryAttemptResponse>> ListAsync(Guid deliveryId, CancellationToken cancellationToken)
    {
        var actor = await access.ActorAsync(cancellationToken);
        await access.EnsureVisibleAsync(actor, deliveryId, cancellationToken);

        return await queries.AttemptsAsync(deliveryId, cancellationToken);
    }

    // FLOW_2 §8: after an attempt that left goods undelivered, the store must decide (an open incident blocks the next
    // dispatch) when the reason is not a plain retry (damaged goods, refusal, wrong address), and after every
    // MaxUnsuccessfulAttempts-th unsuccessful attempt of the delivery (call the customer: deliver again or cancel).
    private void OpenIncidentIfDecisionNeeded(
        Delivery delivery, DeliveryAttempt attempt, HashSet<DeliveryIncidentType> openTypes, Guid actorId, DateTimeOffset now)
    {
        if (attempt.Status is not (DeliveryAttemptStatus.Failed or DeliveryAttemptStatus.PartialSuccess))
        {
            return;
        }

        var reason = attempt.FailureReasonCode;
        var type = EnumText.TryParse<DeliveryIncidentType>(reason, out var parsed) ? parsed : DeliveryIncidentType.Other;
        var unsuccessful = delivery.Attempts.Count(a => !a.IsDeleted
            && a.Status is DeliveryAttemptStatus.Failed or DeliveryAttemptStatus.PartialSuccess);
        var needsDecision = reason is not null && DecisionReasons.Contains(reason) && !openTypes.Contains(type);
        var limitReached = unsuccessful % MaxUnsuccessfulAttempts == 0 && openTypes.Count == 0;
        if (!needsDecision && !limitReached)
        {
            return;
        }

        var text = $"Lần giao #{attempt.AttemptNumber} không giao hết hàng: {ReasonText(reason)}.";
        if (limitReached)
        {
            text += $" Đã {unsuccessful} lần giao không thành công: liên hệ khách rồi quyết định giao lại hoặc hủy phần còn lại.";
        }

        if (Texts.Clean(attempt.Note) is { } note)
        {
            text += $" Ghi chú của nhân viên giao: {note}";
        }

        var incident = new DeliveryIncident(delivery.Id, type, text.Length > 1000 ? text[..1000] : text, actorId, now, attempt.Id);
        context.DeliveryIncidents.Add(incident);
        audit.Record("DELIVERY_INCIDENT_REPORTED", "DELIVERY", delivery.Id, delivery.StoreId, null,
            new { incident.Id, incidentType = EnumText.Format(type), automatic = true, attempt.AttemptNumber, unsuccessfulAttempts = unsuccessful });
    }

    // Unsuccessful attempts after which the store has to decide before the next trip.
    public const int MaxUnsuccessfulAttempts = 3;

    private static readonly HashSet<string> DecisionReasons = ["DAMAGED", "CUSTOMER_REFUSED", "ADDRESS_ISSUE"];

    private static string ReasonText(string? code) => code switch
    {
        "CUSTOMER_ABSENT" => "khách vắng nhà",
        "UNREACHABLE" => "không liên lạc được khách",
        "CUSTOMER_REFUSED" => "khách từ chối nhận hàng",
        "DAMAGED" => "hàng bị hư hỏng",
        "WEATHER" => "thời tiết xấu",
        "VEHICLE_ISSUE" => "xe gặp sự cố",
        "ADDRESS_ISSUE" => "sai hoặc không tìm thấy địa chỉ",
        "OTHER" => "lý do khác",
        "EXCHANGE_REFUSED" => "hàng đổi không đạt khi kiểm tra",
        _ => "không ghi lý do",
    };

    private async Task<Delivery> LockAndLoadAsync(DeliveryAccess.Actor actor, Guid id, CancellationToken cancellationToken)
    {
        await locks.LockDeliveryAsync(id, cancellationToken);

        return await access.Scope(actor)
                .Include(d => d.Items).ThenInclude(i => i.LotAllocations)
                .Include(d => d.Attempts).ThenInclude(a => a.Items)
                .FirstOrDefaultAsync(d => d.Id == id, cancellationToken)
            ?? throw new NotFoundException("Delivery", id);
    }
}
