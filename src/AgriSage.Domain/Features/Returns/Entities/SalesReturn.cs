using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Customers.Entities;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Returns.Enums;

namespace AgriSage.Domain.Features.Returns.Entities;

// Post-fulfillment return case; aggregate root for its lines and Refunds (database design §35.9–35.11).
// A delivery refusal before fulfillment is a Delivery Incident, not a Sales Return. The original Order is
// never rewritten. RETURN_IN stock movements, RETURN debt transactions, "already returned" totals and
// refund execution are done by the calling use cases; this aggregate only records and checks them.
public sealed class SalesReturn : SoftDeletableEntity
{
    private readonly List<SalesReturnItem> _items = [];
    private readonly List<Refund> _refunds = [];
    private readonly List<SalesReturnPickup> _pickups = [];

    private SalesReturn()
    {
    }

    public SalesReturn(
        Order order,
        string returnNumber,
        Guid requestedBy,
        DateTimeOffset requestedAt,
        string? reasonSummary = null,
        string? note = null,
        string? evidenceImageUrl = null)
    {
        StoreId = order.StoreId;
        OrderId = order.Id;
        FarmerProfileId = order.FarmerProfileId; // Registered: the original Order's Farmer; walk-in: null.
        ReturnNumber = Guard.NotNullOrWhiteSpace(returnNumber);
        RequestedBy = requestedBy;
        RequestedAt = requestedAt;
        ReasonSummary = reasonSummary;
        Note = note;
        EvidenceImageUrl = evidenceImageUrl;
        Status = SalesReturnStatus.Requested;
    }

    public Guid StoreId { get; private set; }

    public string ReturnNumber { get; private set; } = null!;

    public Guid OrderId { get; private set; }

    public Guid? FarmerProfileId { get; private set; }

    public FarmerProfile? FarmerProfile { get; private set; }

    public SalesReturnStatus Status { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    public Guid RequestedBy { get; private set; }

    public string? ReasonSummary { get; private set; }

    public DateTimeOffset? ApprovedAt { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public DateTimeOffset? ReceivedAt { get; private set; }

    public Guid? ReceivedBy { get; private set; }

    public DateTimeOffset? InspectedAt { get; private set; }

    public Guid? InspectedBy { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public Guid? CancelledBy { get; private set; }

    public string? CancelReason { get; private set; }

    public decimal TotalReturnAmount { get; private set; }

    public decimal TotalRefundAmount { get; private set; }

    public decimal TotalDebtAdjustment { get; private set; }

    public string? Note { get; private set; }

    // The customer's photo at request time lets the store assess the return before approving it.
    public string? EvidenceImageUrl { get; private set; }

    public string CollectionMethod { get; private set; } = "STORE_DROP_OFF";
    public string? PickupRecipientName { get; private set; }
    public string? PickupRecipientPhone { get; private set; }
    public string? PickupAddressLine { get; private set; }
    public string? PickupProvince { get; private set; }
    public string? PickupWard { get; private set; }
    public string? PickupDistrict { get; private set; }
    public decimal? PickupLatitude { get; private set; }
    public decimal? PickupLongitude { get; private set; }
    public Guid? PickupAssignedStoreMemberId { get; private set; }
    public Guid? PickupAssignedBy { get; private set; }
    public DateTimeOffset? PickupAssignedAt { get; private set; }

    // Called once while creating the aggregate; the address is a snapshot, never an address-book reference.
    public void RequestStaffPickup(DeliveryAddress address)
    {
        EnsureStatus(SalesReturnStatus.Requested);
        if (CollectionMethod != StoreDropOff) throw new DomainException("The pickup address is already set.");
        SetPickupAddress(address);
    }

    // Each time a delivery staff member is sent to collect the goods (FLOW_4 §6 pickup attempts, DATABASE_DESIGN
    // §35.28); FAILED and CANCELLED attempts stay as history. The PickupAssigned* columns name the staff member of the
    // open (ASSIGNED or PICKED_UP) attempt and are cleared when that attempt fails or is cancelled.
    public IReadOnlyCollection<SalesReturnPickup> Pickups => _pickups.AsReadOnly();

    // The ASSIGNED or PICKED_UP attempt, if any (at most one).
    public SalesReturnPickup? OpenPickup => ActivePickups.SingleOrDefault(p => p.IsOpen);

    // Sends a delivery staff member (an ACTIVE DELIVERY_STAFF store member, checked by the Application). The same member
    // again only changes the appointment and note; another member cancels the ASSIGNED attempt (kept as history).
    public (SalesReturnPickup Current, SalesReturnPickup? Cancelled) AssignPickup(Guid memberId, Guid actor,
        DateTimeOffset at, DateTimeOffset? scheduledAt = null, string? note = null,
        string reassignReason = "Reassigned to another delivery staff member.")
    {
        EnsureStatus(SalesReturnStatus.Approved);
        if (CollectionMethod != StaffPickup) throw new DomainException("This return has no staff pickup.");
        if (memberId == Guid.Empty || actor == Guid.Empty) throw new DomainException("A pickup assignee and actor are required.");
        EnsureNoPickedUpGoods();
        SalesReturnPickup? cancelled = null;
        if (OpenPickup is { } open)
        {
            if (open.AssignedToMemberId == memberId)
            {
                open.Update(scheduledAt, note);
                return (open, null);
            }

            open.Cancel(actor, at, reassignReason);
            cancelled = open;
        }

        var pickup = new SalesReturnPickup(StoreId, Id, memberId, scheduledAt, note, actor);
        _pickups.Add(pickup);
        PickupAssignedStoreMemberId = memberId;
        PickupAssignedBy = actor;
        PickupAssignedAt = at;
        return (pickup, cancelled);
    }

    // The store calls off the staff member who has not collected the goods yet.
    public SalesReturnPickup CancelPickup(Guid cancelledBy, DateTimeOffset cancelledAt, string reason)
    {
        EnsureStatus(SalesReturnStatus.Approved);
        var open = OpenPickup is { Status: ReturnPickupStatus.Assigned } assigned
            ? assigned
            : throw new DomainException($"Sales return '{ReturnNumber}' has no ASSIGNED pickup to cancel.");
        open.Cancel(cancelledBy, cancelledAt, reason);
        ClearAssignment();
        return open;
    }

    // The staff member collected the goods (photo required); the return stays APPROVED until staff receive them.
    public SalesReturnPickup CompletePickup(Guid pickupId, DateTimeOffset pickedUpAt, string proofImageUrl)
    {
        EnsureStatus(SalesReturnStatus.Approved);
        var pickup = GetPickup(pickupId);
        pickup.MarkPickedUp(pickedUpAt, proofImageUrl);
        return pickup;
    }

    // The goods could not be collected; the store may send someone again.
    public SalesReturnPickup FailPickup(Guid pickupId, DateTimeOffset failedAt, string reason)
    {
        EnsureStatus(SalesReturnStatus.Approved);
        var pickup = GetPickup(pickupId);
        pickup.Fail(failedAt, reason);
        ClearAssignment();
        return pickup;
    }

    // Staff change how the goods reach the store while REQUESTED or APPROVED, never once a staff member holds them.
    // To STORE_DROP_OFF: the open attempt is cancelled and the pickup address removed (returned so it can be told).
    public SalesReturnPickup? ChangeToDropOff(Guid changedBy, DateTimeOffset changedAt, string cancelReason)
    {
        EnsureStatus(SalesReturnStatus.Requested, SalesReturnStatus.Approved);
        if (CollectionMethod != StaffPickup) throw new DomainException("The customer already brings the goods.");
        EnsureNoPickedUpGoods();
        var open = OpenPickup;
        open?.Cancel(changedBy, changedAt, cancelReason);
        ClearAssignment();
        CollectionMethod = StoreDropOff;
        PickupRecipientName = null;
        PickupRecipientPhone = null;
        PickupAddressLine = null;
        PickupProvince = null;
        PickupWard = null;
        PickupDistrict = null;
        PickupLatitude = null;
        PickupLongitude = null;
        return open;
    }

    // To STAFF_PICKUP: needs the address (a snapshot) where the goods are collected.
    public void ChangeToStaffPickup(DeliveryAddress address)
    {
        EnsureStatus(SalesReturnStatus.Requested, SalesReturnStatus.Approved);
        if (CollectionMethod != StoreDropOff) throw new DomainException("A staff member already collects the goods.");
        SetPickupAddress(address);
    }

    public const string StoreDropOff = "STORE_DROP_OFF";
    public const string StaffPickup = "STAFF_PICKUP";

    private void SetPickupAddress(DeliveryAddress address)
    {
        address.Validate();
        CollectionMethod = StaffPickup;
        PickupRecipientName = address.RecipientName;
        PickupRecipientPhone = address.RecipientPhone;
        PickupAddressLine = address.AddressLine;
        PickupProvince = address.Province;
        PickupWard = address.Ward;
        PickupDistrict = address.District;
        PickupLatitude = address.Latitude;
        PickupLongitude = address.Longitude;
    }

    private void ClearAssignment()
    {
        PickupAssignedStoreMemberId = null;
        PickupAssignedBy = null;
        PickupAssignedAt = null;
    }

    public IReadOnlyCollection<SalesReturnItem> Items => _items.AsReadOnly();

    public IReadOnlyCollection<Refund> Refunds => _refunds.AsReadOnly();

    // alreadyReturnedBaseQuantity: this Order Item's quantity on all other returns that are not REJECTED or
    // CANCELLED, calculated by the Application. Price and conversion are snapshotted from the Order Item.
    // The source must match the Order's fulfillment type: DELIVERY → lot allocation, PICKUP → original
    // sale stock movement item.
    public SalesReturnItem AddItem(
        Order order,
        OrderItem orderItem,
        long returnedBaseQuantity,
        long alreadyReturnedBaseQuantity,
        Guid inventoryLotId,
        string reasonCode,
        Guid? deliveryItemId = null,
        Guid? deliveryItemLotAllocationId = null,
        Guid? originalStockMovementItemId = null,
        decimal? originalCogsUnitCost = null)
    {
        EnsureStatus(SalesReturnStatus.Requested);

        if (order.Id != OrderId)
        {
            throw new DomainException("The order is not this return's order.");
        }

        if (orderItem.OrderId != OrderId || orderItem.IsDeleted)
        {
            throw new DomainException("The order item does not belong to this return's order.");
        }

        var sourceMatches = order.FulfillmentType == FulfillmentType.Delivery
            ? deliveryItemLotAllocationId is not null && originalStockMovementItemId is null
            : originalStockMovementItemId is not null && deliveryItemLotAllocationId is null;

        if (!sourceMatches)
        {
            throw new DomainException(order.FulfillmentType == FulfillmentType.Delivery
                ? "A DELIVERY order's return line references its delivery lot allocation only."
                : "A PICKUP order's return line references its original sale stock movement item only.");
        }

        Guard.NotNegative(alreadyReturnedBaseQuantity);

        var onThisReturn = ActiveItems.Where(i => i.OrderItemId == orderItem.Id).Sum(i => i.ReturnedBaseQuantity);
        var returnable = orderItem.FulfilledBaseQuantity - alreadyReturnedBaseQuantity - onThisReturn;

        if (Guard.Positive(returnedBaseQuantity) > returnable)
        {
            throw new DomainException(
                $"Cannot return {returnedBaseQuantity} base units; only {Math.Max(returnable, 0)} fulfilled units remain returnable.");
        }

        var item = new SalesReturnItem(
            Id,
            orderItem.Id,
            inventoryLotId,
            returnedBaseQuantity,
            orderItem.UnitPrice,
            orderItem.ConversionToBaseSnapshot,
            reasonCode,
            deliveryItemId,
            deliveryItemLotAllocationId,
            originalStockMovementItemId,
            originalCogsUnitCost);

        _items.Add(item);
        RecalculateReturnAmount();

        return item;
    }

    // Store return policy (2026-12-03, enforced by the use cases at create and approval): each order item comes back in
    // whole selling units (a bag, a bottle), so the quantity over its lines is a multiple of the conversion; the lines
    // may split a unit across lots.
    public void EnsureWholeSellingUnits()
    {
        foreach (var group in ActiveItems.GroupBy(i => i.OrderItemId))
        {
            var conversion = group.First().ConversionToBaseSnapshot;
            if (group.Sum(i => i.ReturnedBaseQuantity) % conversion != 0)
            {
                throw new DomainException(
                    $"Goods come back in whole selling units: the quantity of order item {group.Key} must be a multiple of {conversion}.");
            }
        }
    }

    public void RemoveItem(Guid itemId, Guid? deletedBy, DateTimeOffset deletedAt)
    {
        EnsureStatus(SalesReturnStatus.Requested);
        GetItem(itemId).RemoveFromAggregate(deletedBy, deletedAt);
        RecalculateReturnAmount();
    }

    public void Approve(Guid approvedBy, DateTimeOffset approvedAt)
    {
        EnsureStatus(SalesReturnStatus.Requested);

        if (!ActiveItems.Any())
        {
            throw new DomainException($"Sales return '{ReturnNumber}' has no lines to approve.");
        }

        Status = SalesReturnStatus.Approved;
        ApprovedBy = approvedBy;
        ApprovedAt = approvedAt;
    }

    // Status only (no rejected_* columns); actor and reason are recorded through audit logging.
    public void Reject()
    {
        EnsureStatus(SalesReturnStatus.Requested);
        Status = SalesReturnStatus.Rejected;
    }

    // Returns the attempt it called off, if a staff member was still on the way (so the Application can tell them).
    public SalesReturnPickup? Cancel(Guid cancelledBy, DateTimeOffset cancelledAt, string? reason = null)
    {
        EnsureStatus(SalesReturnStatus.Requested, SalesReturnStatus.Approved);
        // A staff member holding the goods must bring them back first; one still on the way is called off.
        EnsureNoPickedUpGoods();
        var open = OpenPickup;
        if (open is not null)
        {
            open.Cancel(cancelledBy, cancelledAt, string.IsNullOrWhiteSpace(reason) ? "Sales return cancelled." : reason);
            ClearAssignment();
        }

        Status = SalesReturnStatus.Cancelled;
        CancelledBy = cancelledBy;
        CancelledAt = cancelledAt;
        CancelReason = reason;
        return open;
    }

    public void MarkReceived(Guid receivedBy, DateTimeOffset receivedAt)
    {
        EnsureStatus(SalesReturnStatus.Approved);
        // RECEIVED means the goods are at the store: with a staff pickup, the staff member must have collected them.
        if (CollectionMethod == StaffPickup && OpenPickup?.Status != ReturnPickupStatus.PickedUp)
        {
            throw new DomainException(
                $"Sales return '{ReturnNumber}' is collected by a staff member: the pickup must be PICKED_UP before receiving.");
        }

        Status = SalesReturnStatus.Received;
        ReceivedBy = receivedBy;
        ReceivedAt = receivedAt;
    }

    public void InspectItem(Guid itemId, ReturnConditionStatus conditionStatus, string? inspectionNote = null)
    {
        EnsureStatus(SalesReturnStatus.Received);
        GetItem(itemId).Inspect(conditionStatus, inspectionNote);
        RecalculateReturnAmount();
    }

    // A packaging may be split across FEFO lots or several returns. Allocate the difference of
    // cumulative rounded values, so splitting cannot refund more than the actual selling price.
    public void AllocateInventoryCost(Guid itemId, decimal value)
    {
        EnsureStatus(SalesReturnStatus.Received);
        GetItem(itemId).AllocateInventoryCost(value);
    }

    public void AllocateAcceptedValues(IReadOnlyDictionary<Guid, (long Quantity, decimal Value)> settled)
    {
        EnsureStatus(SalesReturnStatus.Received);
        foreach (var group in ActiveItems.Where(i => i.IsAccepted).GroupBy(i => i.OrderItemId))
        {
            var (quantity, value) = settled.GetValueOrDefault(group.Key);
            foreach (var item in group.OrderBy(i => i.Id))
            {
                quantity = checked(quantity + item.ReturnedBaseQuantity);
                var cumulative = CostRounding.RoundMoney(quantity * item.SellingUnitPriceSnapshot / item.ConversionToBaseSnapshot);
                item.AllocateReturnValue(cumulative - value);
                value = cumulative;
            }
        }
        RecalculateReturnAmount();
    }

    // Records the settlement once: unpaid attributable debt is reduced first (amount calculated by the
    // Application), the already-paid remainder is refunded, so each returned value is compensated exactly once.
    public void CompleteInspection(Guid inspectedBy, DateTimeOffset inspectedAt, decimal debtAdjustmentAmount)
    {
        EnsureStatus(SalesReturnStatus.Received);

        if (ActiveItems.Any(i => !i.IsInspected))
        {
            throw new DomainException($"Sales return '{ReturnNumber}' has lines that are not inspected yet.");
        }

        if (ActiveItems.Any(i => i.RequiresCompensationReview))
            throw new DomainException("Reinspect unsellable goods under the current compensation policy before settlement.");

        if (Guard.NonNegativeMoney(debtAdjustmentAmount) > TotalReturnAmount)
        {
            throw new DomainException(
                $"Debt adjustment {debtAdjustmentAmount} exceeds the total return value {TotalReturnAmount}.");
        }

        TotalDebtAdjustment = debtAdjustmentAmount;
        TotalRefundAmount = TotalReturnAmount - debtAdjustmentAmount;
        Status = ActiveItems.Any(i => i.IsAccepted) ? SalesReturnStatus.Inspected : SalesReturnStatus.Rejected;
        InspectedBy = inspectedBy;
        InspectedAt = inspectedAt;
    }

    public void LinkReturnStockMovement(Guid itemId, Guid stockMovementId)
    {
        EnsureResolving();
        GetItem(itemId).LinkReturnStockMovement(stockMovementId);
        MarkResolutionStep();
    }

    public void LinkDebtAdjustmentTransaction(Guid itemId, Guid debtTransactionId)
    {
        EnsureResolving();

        if (TotalDebtAdjustment == 0)
        {
            throw new DomainException($"Sales return '{ReturnNumber}' has no debt adjustment.");
        }

        GetItem(itemId).LinkDebtAdjustmentTransaction(debtTransactionId);
        MarkResolutionStep();
    }

    public Refund RequestRefund(
        string refundNumber,
        RefundMethod refundMethod,
        decimal amount,
        Guid requestedBy,
        DateTimeOffset requestedAt,
        Guid? originalPaymentId = null,
        string? note = null,
        string? externalReference = null)
    {
        EnsureResolving();

        var committed = ActiveRefunds.Where(r => r.CountsTowardRefundTotal).Sum(r => r.Amount);

        if (committed + Guard.PositiveMoney(amount) > TotalRefundAmount)
        {
            throw new DomainException(
                $"Refund {amount} exceeds the remaining refundable amount {TotalRefundAmount - committed}.");
        }

        var refund = new Refund(Id, StoreId, refundNumber, refundMethod, amount, requestedBy, requestedAt, originalPaymentId, note);
        refund.SetPendingDetails(externalReference, null);
        _refunds.Add(refund);

        return refund;
    }

    public void CompleteRefund(
        Guid refundId,
        Guid completedBy,
        DateTimeOffset completedAt,
        string? externalReference = null,
        string? proofFileUrl = null,
        string? note = null)
    {
        EnsureResolving();
        var refund = GetRefund(refundId);
        refund.SetPendingDetails(null, note);
        refund.Complete(completedBy, completedAt, externalReference, proofFileUrl);
        MarkResolutionStep();
    }

    public void FailRefund(Guid refundId, string? note = null)
    {
        EnsureResolving();
        var refund = GetRefund(refundId);
        refund.SetPendingDetails(null, note);
        refund.Fail();
    }

    public void CancelRefund(Guid refundId, Guid cancelledBy, DateTimeOffset cancelledAt, string? reason = null)
    {
        EnsureResolving();
        GetRefund(refundId).Cancel(cancelledBy, cancelledAt, reason);
    }

    // COMPLETED: every RESTOCK line has its RETURN_IN and completed refunds equal the refund total.
    public void Complete(DateTimeOffset completedAt)
    {
        EnsureResolving();

        if (ActiveItems.Any(i => i.InventoryDisposition == InventoryDisposition.Restock && i.ReturnStockMovementId is null))
        {
            throw new DomainException($"Sales return '{ReturnNumber}' has RESTOCK lines without a RETURN_IN stock movement.");
        }

        var refunded = ActiveRefunds.Where(r => r.Status == RefundStatus.Completed).Sum(r => r.Amount);

        if (refunded != TotalRefundAmount)
        {
            throw new DomainException(
                $"Completed refunds {refunded} do not equal the refund total {TotalRefundAmount}.");
        }

        Status = SalesReturnStatus.Completed;
        CompletedAt = completedAt;
    }

    protected override void EnsureCanBeDeleted() => EnsureStatus(SalesReturnStatus.Requested);

    // Called once the inspection's stock/debt steps are linked. Remaining money is handled by the refund flow.
    public void FinishInspectionResolution(DateTimeOffset at)
    {
        EnsureResolving();
        if (ActiveItems.Any(i => i.InventoryDisposition == InventoryDisposition.Restock && i.ReturnStockMovementId is null))
        {
            throw new DomainException("Every RESTOCK line must be linked before finishing inspection resolution.");
        }
        if (TotalRefundAmount == 0)
            Complete(at);
        else
            Status = SalesReturnStatus.PartiallyResolved;
    }

    private IEnumerable<SalesReturnItem> ActiveItems => _items.Where(i => !i.IsDeleted);

    private IEnumerable<Refund> ActiveRefunds => _refunds.Where(r => !r.IsDeleted);

    private IEnumerable<SalesReturnPickup> ActivePickups => _pickups.Where(p => !p.IsDeleted);

    private SalesReturnPickup GetPickup(Guid pickupId) =>
        ActivePickups.SingleOrDefault(p => p.Id == pickupId)
        ?? throw new DomainException($"Pickup '{pickupId}' was not found on sales return '{ReturnNumber}'.");

    private void EnsureNoPickedUpGoods()
    {
        if (CollectionMethod == StaffPickup && Status == SalesReturnStatus.Approved
            && ActivePickups.Any(p => p.Status == ReturnPickupStatus.PickedUp))
        {
            throw new DomainException(
                $"A staff member holds the goods of sales return '{ReturnNumber}': receive them at the store first.");
        }
    }

    private SalesReturnItem GetItem(Guid itemId) =>
        ActiveItems.SingleOrDefault(i => i.Id == itemId)
        ?? throw new DomainException($"Line '{itemId}' was not found on sales return '{ReturnNumber}'.");

    private Refund GetRefund(Guid refundId) =>
        ActiveRefunds.SingleOrDefault(r => r.Id == refundId)
        ?? throw new DomainException($"Refund '{refundId}' was not found on sales return '{ReturnNumber}'.");

    private void RecalculateReturnAmount()
    {
        if (Status == SalesReturnStatus.Requested)
        {
            foreach (var group in ActiveItems.GroupBy(i => i.OrderItemId))
            {
                long quantity = 0;
                decimal value = 0;
                foreach (var item in group.OrderBy(i => i.Id))
                {
                    quantity = checked(quantity + item.ReturnedBaseQuantity);
                    var cumulative = CostRounding.RoundMoney(quantity * item.SellingUnitPriceSnapshot / item.ConversionToBaseSnapshot);
                    item.AllocateReturnValue(cumulative - value);
                    value = cumulative;
                }
            }
        }
        TotalReturnAmount = ActiveItems.Sum(i => i.ReturnValue);
    }

    private void MarkResolutionStep()
    {
        if (Status == SalesReturnStatus.Inspected)
        {
            Status = SalesReturnStatus.PartiallyResolved;
        }
    }

    private void EnsureResolving() => EnsureStatus(SalesReturnStatus.Inspected, SalesReturnStatus.PartiallyResolved);

    private void EnsureStatus(params SalesReturnStatus[] allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new DomainException($"Sales return '{ReturnNumber}' is {Status}; this action is not allowed.");
        }
    }
}
