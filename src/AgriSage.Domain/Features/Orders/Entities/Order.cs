using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Customers.Entities;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;

namespace AgriSage.Domain.Features.Orders.Entities;

// Online Farmer order or Store counter order; aggregate root for Order Items and for the Refunds of order
// prepayment left unused when the Order is cancelled in full or in part (database design §35.18).
// Lifecycle (database design §35.4): PENDING_CONFIRMATION → CONFIRMED → [PREPARING] → READY_FOR_FULFILLMENT,
// then status is derived from fulfilled/cancelled quantities. Items change only while PENDING_CONFIRMATION.
// Credit profile checks, reservations, payments and debt posting are done by the calling use cases.
public sealed class Order : SoftDeletableEntity, IHasConcurrencyVersion
{
    private readonly List<OrderItem> _items = [];
    private readonly List<Refund> _cancellationRefunds = [];

    private Order()
    {
    }

    public Order(
        Guid storeId,
        string orderNumber,
        OrderSource source,
        CustomerType customerType,
        Guid createdBy,
        string customerNameSnapshot,
        SettlementType settlementType,
        FulfillmentType fulfillmentType,
        Guid? farmerProfileId = null,
        string? customerPhoneSnapshot = null,
        Guid? customerGroupIdSnapshot = null,
        Guid? priceListIdSnapshot = null,
        DeliveryAddress? deliveryAddress = null,
        Guid? sourceAddressId = null,
        string? note = null)
    {
        EnsureCustomerAndSettlement(customerType, farmerProfileId, settlementType);

        StoreId = storeId;
        OrderNumber = Guard.NotNullOrWhiteSpace(orderNumber);
        Source = source;
        CustomerType = customerType;
        FarmerProfileId = farmerProfileId;
        CreatedBy = createdBy;
        CustomerNameSnapshot = Guard.NotNullOrWhiteSpace(customerNameSnapshot);
        CustomerPhoneSnapshot = customerPhoneSnapshot;
        CustomerGroupIdSnapshot = customerGroupIdSnapshot;
        PriceListIdSnapshot = priceListIdSnapshot;
        SettlementType = settlementType;
        if (settlementType == SettlementType.Cod && fulfillmentType != FulfillmentType.Delivery)
            throw new DomainException("COD is only available for delivery orders.");
        FulfillmentType = fulfillmentType;
        SourceAddressId = sourceAddressId;
        Note = note;
        Status = OrderStatus.PendingConfirmation;
        SetDeliveryAddress(deliveryAddress);
    }

    public Guid StoreId { get; private set; }

    public string OrderNumber { get; private set; } = null!;

    public OrderSource Source { get; private set; }

    public CustomerType CustomerType { get; private set; }

    public Guid? FarmerProfileId { get; private set; }

    public FarmerProfile? FarmerProfile { get; private set; }

    public Guid CreatedBy { get; private set; }

    public Guid? CustomerGroupIdSnapshot { get; private set; }

    public Guid? PriceListIdSnapshot { get; private set; }

    public string CustomerNameSnapshot { get; private set; } = null!;

    public string? CustomerPhoneSnapshot { get; private set; }

    public SettlementType SettlementType { get; private set; }

    // Captured at confirmation of a CREDIT order; later Credit Tier changes do not alter it.
    public int? CreditTermDaysSnapshot { get; private set; }

    // The credit terms the customer agreed to, when, and who ticked the box (the customer, or the staff member who read the
    // terms at the counter). Null on orders without a plan; later policy or tier changes do not alter them.
    public CreditPlanType? CreditPlan { get; private set; }

    public int? CreditInstallments { get; private set; }

    public CreditScheduleRules? AcceptedSchedule { get; private set; }
    public Guid? AcceptedTierId { get; private set; }
    public int? CreditInterestFreeMonths { get; private set; }

    public decimal? CreditMonthlyRate { get; private set; }

    public decimal? CreditOverdueMonthlyRate { get; private set; }

    public DateTimeOffset? CreditTermsAcceptedAt { get; private set; }

    public Guid? CreditTermsAcceptedBy { get; private set; }

    // The store owner let this CREDIT order through although the customer has debt overdue past the store's limit
    // (2026-12-18): who, when and why. Null on every other order.
    public Guid? OverdueCreditAllowedBy { get; private set; }

    public DateTimeOffset? OverdueCreditAllowedAt { get; private set; }

    public string? OverdueCreditReason { get; private set; }

    public bool OverdueCreditAllowed => OverdueCreditAllowedAt is not null;

    public CreditTerms? AcceptedCreditTerms => CreditPlan is { } plan
        ? CreditTerms.Restore(plan, CreditInstallments!.Value, CreditInterestFreeMonths!.Value, CreditMonthlyRate!.Value, CreditOverdueMonthlyRate!.Value)
            with { Rules = AcceptedSchedule ?? CreditScheduleRules.Legacy, TierId = AcceptedTierId }
        : null;

    // Origin season of a CREDIT order's debt (D9), fixed at confirmation; partial or late deliveries keep it.
    public Guid? CropSeasonId { get; private set; }

    public FulfillmentType FulfillmentType { get; private set; }

    public Guid? SourceAddressId { get; private set; }

    public string? RecipientNameSnapshot { get; private set; }

    public string? RecipientPhoneSnapshot { get; private set; }

    public string? DeliveryAddressLine { get; private set; }

    public string? DeliveryWard { get; private set; }

    public string? DeliveryDistrict { get; private set; }

    public string? DeliveryProvince { get; private set; }

    public decimal? DeliveryLatitude { get; private set; }

    public decimal? DeliveryLongitude { get; private set; }

    public OrderStatus Status { get; private set; }

    public decimal SubtotalAmount { get; private set; }

    public decimal TotalAmount { get; private set; }

    public string? Note { get; private set; }

    public DateTimeOffset? ConfirmedAt { get; private set; }

    public Guid? ConfirmedBy { get; private set; }

    public DateTimeOffset? PickupCompletedAt { get; private set; }

    public Guid? PickupCompletedBy { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public Guid? CancelledBy { get; private set; }

    public string? CancelReason { get; private set; }

    public long Version { get; private set; }

    public IReadOnlyCollection<OrderItem> Items => _items.AsReadOnly();

    public IReadOnlyCollection<Refund> CancellationRefunds => _cancellationRefunds.AsReadOnly();

    public OrderItem AddItem(
        StoreProduct storeProduct,
        ProductPackaging productPackaging,
        string productSkuSnapshot,
        string productNameSnapshot,
        string packagingNameSnapshot,
        long quantity,
        decimal suggestedUnitPrice,
        PriceOverride? priceOverride = null)
    {
        EnsurePending();

        if (storeProduct.IsDeleted || productPackaging.IsDeleted)
        {
            throw new DomainException("Cannot order a deleted store product or packaging.");
        }

        productPackaging.EnsureBelongsTo(storeProduct);

        var item = new OrderItem(
            Id,
            storeProduct.Id,
            productPackaging.Id,
            productSkuSnapshot,
            productNameSnapshot,
            packagingNameSnapshot,
            quantity,
            productPackaging.ConversionToBase,
            suggestedUnitPrice,
            priceOverride);

        _items.Add(item);
        RecalculateTotals();

        return item;
    }

    public void UpdateItemQuantity(Guid itemId, long quantity)
    {
        EnsurePending();
        GetItem(itemId).ChangeQuantity(quantity);
        RecalculateTotals();
    }

    // Null restores the suggested price.
    public void OverrideItemPrice(Guid itemId, PriceOverride? priceOverride)
    {
        EnsurePending();
        GetItem(itemId).ApplyPrice(priceOverride);
        RecalculateTotals();
    }

    public void RemoveItem(Guid itemId, Guid? deletedBy, DateTimeOffset deletedAt)
    {
        EnsurePending();
        GetItem(itemId).RemoveFromAggregate(deletedBy, deletedAt);
        RecalculateTotals();
    }

    public void UpdateDeliveryAddress(DeliveryAddress? deliveryAddress, Guid? sourceAddressId)
    {
        EnsurePending();
        SetDeliveryAddress(deliveryAddress);
        SourceAddressId = sourceAddressId;
    }

    public void ChangeNote(string? note)
    {
        EnsurePending();
        Note = note;
    }

    public void AcceptCreditTerms(CreditTerms terms, Guid acceptedBy, DateTimeOffset acceptedAt)
    {
        EnsurePending();
        if (SettlementType != SettlementType.Credit) throw new DomainException("Only a CREDIT order has credit terms.");
        CreditPlan = terms.Plan;
        CreditInstallments = terms.Installments;
        AcceptedSchedule = terms.Rules;
        AcceptedTierId = terms.TierId;
        CreditInterestFreeMonths = terms.InterestFreeMonths;
        CreditMonthlyRate = terms.MonthlyRate;
        CreditOverdueMonthlyRate = terms.OverdueMonthlyRate;
        CreditTermsAcceptedAt = acceptedAt;
        CreditTermsAcceptedBy = Guard.NotEmpty(acceptedBy);
    }

    // The owner's exception to the overdue-debt rule, for this order only. The caller checks that the actor is the owner.
    public void AllowOverdueCredit(Guid allowedBy, DateTimeOffset allowedAt, string reason)
    {
        EnsurePending();
        if (SettlementType != SettlementType.Credit) throw new DomainException("Only a CREDIT order can be allowed despite overdue debt.");
        OverdueCreditAllowedBy = Guard.NotEmpty(allowedBy);
        OverdueCreditAllowedAt = allowedAt;
        OverdueCreditReason = Guard.NotNullOrWhiteSpace(reason).Trim();
    }

    // cropSeasonId: the debt-collection season the CREDIT order belongs to, fixed at confirmation (CS-04, D15); null when
    // no season covers the confirmation day and the credit-tier term applies.
    public void Confirm(Guid confirmedBy, DateTimeOffset confirmedAt, int? creditTermDays = null, Guid? cropSeasonId = null)
    {
        if (cropSeasonId is not null && (SettlementType != SettlementType.Credit || cropSeasonId == Guid.Empty))
        {
            throw new DomainException("Only a CREDIT order carries a crop season.");
        }

        EnsurePending();

        if (!ActiveItems.Any())
        {
            throw new DomainException($"Order '{OrderNumber}' has no items to confirm.");
        }

        if (SettlementType == SettlementType.Credit)
        {
            if (creditTermDays is null or < 0)
            {
                throw new DomainException("A CREDIT order requires a non-negative credit term (days) at confirmation.");
            }
        }
        else if (creditTermDays is not null)
        {
            throw new DomainException("Only CREDIT orders carry a credit term.");
        }

        CreditTermDaysSnapshot = creditTermDays;
        CropSeasonId = cropSeasonId;
        Status = OrderStatus.Confirmed;
        ConfirmedBy = confirmedBy;
        ConfirmedAt = confirmedAt;
    }

    public void MarkOutForDelivery()
    {
        EnsureFulfillable();
        Status = OrderStatus.OutForDelivery;
    }

    public void ResumePreparationAfterReturn()
    {
        if (Status == OrderStatus.OutForDelivery)
            Status = ActiveItems.Any(i => i.FulfilledBaseQuantity > 0) ? OrderStatus.PartiallyFulfilled : OrderStatus.Preparing;
    }

    public void StartPreparing()
    {
        EnsureStatus(OrderStatus.Confirmed);
        Status = OrderStatus.Preparing;
    }

    public void MarkReadyForFulfillment()
    {
        EnsureStatus(OrderStatus.Confirmed, OrderStatus.Preparing);
        Status = OrderStatus.ReadyForFulfillment;
    }

    // COD may have delivered all goods while money is still missing. Payment allocation closes it later.
    public void AwaitCodPayment()
    {
        if (SettlementType == SettlementType.Cod && Status == OrderStatus.Completed)
        {
            Status = OrderStatus.PartiallyFulfilled;
            CompletedAt = null;
        }
    }

    public void CompleteCodIfPaid(decimal paid, Guid actorId, DateTimeOffset at)
    {
        if (SettlementType != SettlementType.Cod || Status is OrderStatus.PendingConfirmation or OrderStatus.Cancelled
            or OrderStatus.PartiallyCancelled) return;
        var value = ActiveItems.Sum(i => i.FulfilledBaseQuantity * i.UnitPrice / i.ConversionToBaseSnapshot);
        if (ActiveItems.All(i => i.RemainingBaseQuantity == 0) && value <= paid)
            RefreshFulfillmentStatus(actorId, at);
    }

    // Records base quantity actually handed over (pickup) or delivered.
    public void RecordFulfillment(Guid itemId, long baseQuantity, Guid performedBy, DateTimeOffset performedAt)
    {
        EnsureFulfillable();
        GetItem(itemId).Fulfill(baseQuantity);
        RefreshFulfillmentStatus(performedBy, performedAt);
    }

    // The reason is kept on the order when this ends it (CANCELLED or PARTIALLY_CANCELLED).
    public void CancelItemRemaining(Guid itemId, Guid cancelledBy, DateTimeOffset cancelledAt, string? reason = null)
    {
        EnsureFulfillable();
        GetItem(itemId).CancelRemaining();
        RefreshFulfillmentStatus(cancelledBy, cancelledAt);

        if (Status is OrderStatus.Cancelled or OrderStatus.PartiallyCancelled)
        {
            CancelReason = reason;
        }
    }

    // A credit order with a plan is received once (policy of 2026-12-15): its schedule starts that day, so what the customer did
    // not take is cancelled instead of following later. Returns whether anything was cancelled.
    public bool CancelUnreceivedCreditGoods(Guid cancelledBy, DateTimeOffset cancelledAt, string reason)
    {
        if (CreditPlan is null || ActiveItems.All(i => i.FulfilledBaseQuantity == 0)) return false;
        var open = ActiveItems.Where(i => i.RemainingBaseQuantity > 0).ToList();
        if (open.Count == 0) return false;
        foreach (var item in open) item.CancelRemaining();
        RefreshFulfillmentStatus(cancelledBy, cancelledAt);
        CancelReason = reason;
        return true;
    }

    // Full cancellation is only possible before anything has been fulfilled.
    public void Cancel(Guid cancelledBy, DateTimeOffset cancelledAt, string? reason = null)
    {
        EnsureStatus(
            OrderStatus.PendingConfirmation,
            OrderStatus.Confirmed,
            OrderStatus.Preparing,
            OrderStatus.ReadyForFulfillment,
            OrderStatus.OutForDelivery);

        foreach (var item in ActiveItems.Where(i => i.RemainingBaseQuantity > 0))
        {
            item.CancelRemaining();
        }

        Status = OrderStatus.Cancelled;
        CancelledBy = cancelledBy;
        CancelledAt = cancelledAt;
        CancelReason = reason;
    }

    // Money paid for this Order that will never be consumed because the Order (or its remainder) was cancelled.
    // The caller has reversed the payment's unconsumed ORDER allocation and checks that the amount does not exceed
    // it (cross-aggregate); staff hand the money back outside the system (no automatic payOS refund).
    public Refund RequestCancellationRefund(
        string refundNumber,
        Guid originalPaymentId,
        RefundMethod refundMethod,
        decimal amount,
        Guid requestedBy,
        DateTimeOffset requestedAt,
        string? note = null)
    {
        EnsureStatus(OrderStatus.Cancelled, OrderStatus.PartiallyCancelled);

        var refund = Refund.ForCancelledOrder(
            StoreId, refundNumber, Id, originalPaymentId, refundMethod, amount, requestedBy, requestedAt, note);
        _cancellationRefunds.Add(refund);

        return refund;
    }

    public void CompleteCancellationRefund(
        Guid refundId,
        Guid completedBy,
        DateTimeOffset completedAt,
        string? externalReference = null,
        string? proofFileUrl = null,
        string? note = null)
    {
        var refund = GetCancellationRefund(refundId);
        refund.SetPendingDetails(null, note);
        refund.Complete(completedBy, completedAt, externalReference, proofFileUrl);
    }

    // A failed refund is retried with a new one.
    public void FailCancellationRefund(Guid refundId, string? note = null)
    {
        var refund = GetCancellationRefund(refundId);
        refund.SetPendingDetails(null, note);
        refund.Fail();
    }

    public void CancelCancellationRefund(Guid refundId, Guid cancelledBy, DateTimeOffset cancelledAt, string? reason = null) =>
        GetCancellationRefund(refundId).Cancel(cancelledBy, cancelledAt, reason);

    protected override void EnsureCanBeDeleted() => EnsurePending();

    private IEnumerable<OrderItem> ActiveItems => _items.Where(i => !i.IsDeleted);

    private static void EnsureCustomerAndSettlement(
        CustomerType customerType,
        Guid? farmerProfileId,
        SettlementType settlementType)
    {
        if (customerType == CustomerType.Registered && farmerProfileId is null)
        {
            throw new DomainException("A REGISTERED order requires a Farmer Profile.");
        }

        if (customerType == CustomerType.WalkIn)
        {
            if (farmerProfileId is not null)
            {
                throw new DomainException("A WALK_IN order cannot reference a Farmer Profile.");
            }

            if (settlementType == SettlementType.Credit)
            {
                throw new DomainException("A WALK_IN order can only use FULL_PAYMENT settlement.");
            }
        }
    }

    private void SetDeliveryAddress(DeliveryAddress? deliveryAddress)
    {
        if (FulfillmentType == FulfillmentType.Delivery)
        {
            if (deliveryAddress is null)
            {
                throw new DomainException("A DELIVERY order requires a delivery address.");
            }

            deliveryAddress.Validate();
        }

        RecipientNameSnapshot = deliveryAddress?.RecipientName;
        RecipientPhoneSnapshot = deliveryAddress?.RecipientPhone;
        DeliveryAddressLine = deliveryAddress?.AddressLine;
        DeliveryWard = deliveryAddress?.Ward;
        DeliveryDistrict = deliveryAddress?.District;
        DeliveryProvince = deliveryAddress?.Province;
        DeliveryLatitude = deliveryAddress?.Latitude;
        DeliveryLongitude = deliveryAddress?.Longitude;
    }

    private Refund GetCancellationRefund(Guid refundId) =>
        _cancellationRefunds.SingleOrDefault(r => r.Id == refundId && !r.IsDeleted)
        ?? throw new DomainException($"Refund '{refundId}' was not found on order '{OrderNumber}'.");

    private OrderItem GetItem(Guid itemId) =>
        ActiveItems.SingleOrDefault(i => i.Id == itemId)
        ?? throw new DomainException($"Item '{itemId}' was not found on order '{OrderNumber}'.");

    private void RecalculateTotals()
    {
        SubtotalAmount = ActiveItems.Sum(i => i.LineTotalAmount);
        TotalAmount = SubtotalAmount;
    }

    private void RefreshFulfillmentStatus(Guid actorId, DateTimeOffset at)
    {
        var items = ActiveItems.ToList();
        var fulfilled = items.Sum(i => i.FulfilledBaseQuantity);
        var cancelled = items.Sum(i => i.CancelledBaseQuantity);
        var remaining = items.Sum(i => i.RemainingBaseQuantity);

        if (remaining > 0)
        {
            if (fulfilled > 0)
            {
                Status = OrderStatus.PartiallyFulfilled;
            }

            return;
        }

        if (fulfilled == 0)
        {
            Status = OrderStatus.Cancelled;
            CancelledBy = actorId;
            CancelledAt = at;
            return;
        }

        Status = cancelled == 0 ? OrderStatus.Completed : OrderStatus.PartiallyCancelled;
        CompletedAt = at;

        if (FulfillmentType == FulfillmentType.Pickup)
        {
            PickupCompletedBy = actorId;
            PickupCompletedAt = at;
        }
    }

    private void EnsurePending() => EnsureStatus(OrderStatus.PendingConfirmation);

    private void EnsureFulfillable() =>
        EnsureStatus(
            OrderStatus.Confirmed,
            OrderStatus.Preparing,
            OrderStatus.ReadyForFulfillment,
            OrderStatus.PartiallyFulfilled,
            OrderStatus.OutForDelivery);

    private void EnsureStatus(params OrderStatus[] allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new DomainException($"Order '{OrderNumber}' is {Status}; this action is not allowed.");
        }
    }
}
