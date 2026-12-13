using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Returns.Entities;

namespace AgriSage.Domain.Features.Exchanges.Entities;

public enum ExchangeStatus { Requested, Approved, Received, ReadyToComplete, Completed, Rejected, Cancelled }

// IN_STORE: the Farmer brings the goods and takes the replacement at the counter. AT_HOME: a delivery staff member
// collects the old goods and the replacement is delivered (EXCHANGES.md, exchange at home).
public enum ExchangeMethod { InStore, AtHome }

// How the store pays back a negative difference of an AT_HOME exchange.
public enum ExchangeRefundMethod { CashOnDelivery, BankTransfer }

// How the original order was settled; it decides how the difference is settled (EXCHANGES.md, 2026-12-07):
// CREDIT → debt, ONLINE (payOS) → payOS / store transfer, CASH → cash or transfer.
public enum ExchangeOriginalSettlement { Credit, Online, Cash }

public sealed class SalesExchange : SoftDeletableEntity
{
    private readonly List<ExchangeItem> _items = [];
    private SalesExchange() { }
    public SalesExchange(SalesReturn salesReturn, Guid requestKey, string requestHash, Guid requestedBy, string reason)
    {
        if (requestKey == Guid.Empty) throw new DomainException("An exchange needs an idempotency key.");
        StoreId = salesReturn.StoreId; OrderId = salesReturn.OrderId; SalesReturnId = salesReturn.Id;
        FarmerProfileId = salesReturn.FarmerProfileId; RequestKey = requestKey;
        RequestHash = Guard.NotNullOrWhiteSpace(requestHash); RequestedBy = requestedBy;
        Reason = Guard.NotNullOrWhiteSpace(reason);
    }
    public Guid StoreId { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid SalesReturnId { get; private set; }
    public Guid? FarmerProfileId { get; private set; }
    public Guid RequestKey { get; private set; }
    public string RequestHash { get; private set; } = null!;
    public Guid RequestedBy { get; private set; }
    public string Reason { get; private set; } = null!;
    public ExchangeStatus Status { get; private set; }
    public decimal ReplacementAmount { get; private set; }
    public decimal? Difference { get; private set; }
    public Guid? ReplacementOrderId { get; private set; }
    public string? SettlementReference { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public ExchangeMethod Method { get; private set; }
    public ExchangeRefundMethod? RefundMethod { get; private set; }
    public string? RefundBankName { get; private set; }
    public string? RefundBankAccountNumber { get; private set; }
    public string? RefundBankAccountHolder { get; private set; }
    // One-trip exchange at home (2026-12-07): the driver brings the new goods and takes the old ones in one visit, after a
    // video call in which a store owner or sales staff member decides. Older AT_HOME exchanges (false) keep two trips.
    public bool OneTrip { get; private set; }
    public ExchangeOriginalSettlement? OriginalSettlement { get; private set; }
    // The Farmer pays a positive difference by payOS before this time, otherwise the exchange is cancelled.
    public DateTimeOffset? PaymentDueAt { get; private set; }
    public DateTimeOffset? PaymentRemindedAt { get; private set; }
    // The staff member who decided at the door, and why the exchange was refused there (with a photo).
    public Guid? DoorDecidedBy { get; private set; }
    public string? DoorFailureReason { get; private set; }
    public string? DoorProofUrl { get; private set; }
    public IReadOnlyCollection<ExchangeItem> Items => _items.Where(i => !i.IsDeleted).ToList().AsReadOnly();

    // Before the goods are received. AT_HOME needs a refund method; a bank transfer needs the Farmer's bank details.
    public void ChooseMethod(ExchangeMethod method, ExchangeRefundMethod? refundMethod = null,
        string? bankName = null, string? bankAccountNumber = null, string? bankAccountHolder = null)
    {
        Ensure(ExchangeStatus.Requested, ExchangeStatus.Approved);
        if (ReplacementOrderId is not null) throw new DomainException("The replacement order is already created; cancel the exchange instead.");
        if (method == ExchangeMethod.InStore)
        {
            OneTrip = false; Difference = null; PaymentDueAt = null;
            if (refundMethod is not null || bankName is not null || bankAccountNumber is not null || bankAccountHolder is not null)
                throw new DomainException("An in-store exchange settles at the counter; it has no refund method.");
            Method = method; RefundMethod = null; RefundBankName = RefundBankAccountNumber = RefundBankAccountHolder = null;
            return;
        }
        var refund = refundMethod ?? ExchangeRefundMethod.CashOnDelivery;
        if (refund == ExchangeRefundMethod.BankTransfer)
        {
            var name = Guard.NotNullOrWhiteSpace(bankName).Trim();
            var account = Guard.NotNullOrWhiteSpace(bankAccountNumber).Trim();
            var holder = Guard.NotNullOrWhiteSpace(bankAccountHolder).Trim();
            if (name.Length > 100 || holder.Length > 150 || account.Length is < 6 or > 30 || !account.All(char.IsAsciiDigit))
                throw new DomainException("Bank details: name up to 100 characters, account number of 6 to 30 digits, holder up to 150 characters.");
            RefundBankName = name; RefundBankAccountNumber = account; RefundBankAccountHolder = holder;
        }
        else
        {
            if (bankName is not null || bankAccountNumber is not null || bankAccountHolder is not null)
                throw new DomainException("Bank details are only kept for a refund by bank transfer.");
            RefundBankName = RefundBankAccountNumber = RefundBankAccountHolder = null;
        }
        Method = method; RefundMethod = refund;
    }
    // Set on create. A one-trip exchange is all or nothing at the door, so its difference is known from the request.
    public void UseOneTrip(ExchangeOriginalSettlement settlement, decimal returnValue)
    {
        Ensure(ExchangeStatus.Requested);
        if (Method != ExchangeMethod.AtHome) throw new DomainException("Only an exchange at home is done in one trip.");
        if (_items.Count == 0) throw new DomainException("Select replacement goods first.");
        OneTrip = true; OriginalSettlement = settlement;
        Difference = ReplacementAmount - Guard.NonNegativeMoney(returnValue);
    }
    // Counter exchanges also record how the original was settled (debt rules for a CREDIT original).
    public void RecordOriginalSettlement(ExchangeOriginalSettlement settlement)
    {
        Ensure(ExchangeStatus.Requested);
        OriginalSettlement = settlement;
    }
    public void AddReplacement(OrderItem item)
    {
        Ensure(ExchangeStatus.Requested);
        _items.Add(new ExchangeItem(Id, item));
        ReplacementAmount = _items.Sum(i => i.LineTotal);
    }
    public void Approve() { Ensure(ExchangeStatus.Requested); if (Method != ExchangeMethod.InStore && Items.Count == 0) throw new DomainException("Select replacement goods first."); Status = ExchangeStatus.Approved; }
    public void SetCounterReplacements(IReadOnlyCollection<OrderItem> items, decimal exchangeCredit, Guid actor, DateTimeOffset at)
    {
        Ensure(ExchangeStatus.ReadyToComplete);
        if (Method != ExchangeMethod.InStore || ReplacementOrderId is not null) throw new DomainException("Only an unfinished counter exchange may choose replacements.");
        foreach (var previous in _items.Where(i => !i.IsDeleted).ToList()) previous.RemoveFromAggregate(actor, at);
        foreach (var item in items)
        {
            var previous = _items.SingleOrDefault(i => i.StoreProductId == item.StoreProductId && i.ProductPackagingId == item.ProductPackagingId);
            if (previous is null) _items.Add(new ExchangeItem(Id, item)); else previous.ReplaceSnapshot(item);
        }
        ReplacementAmount = Items.Sum(i => i.LineTotal);
        Difference = items.Count == 0 ? null : ReplacementAmount - Guard.NonNegativeMoney(exchangeCredit);
    }
    public void Reject() { Ensure(ExchangeStatus.Requested); Status = ExchangeStatus.Rejected; }
    public void Cancel() { Ensure(ExchangeStatus.Requested, ExchangeStatus.Approved); Status = ExchangeStatus.Cancelled; }
    public void Receive()
    {
        Ensure(ExchangeStatus.Approved);
        if (OneTrip) throw new DomainException("A one-trip exchange is received at the door, with the delivery.");
        Status = ExchangeStatus.Received;
    }
    // One trip: on approval the replacement DELIVERY order is created (confirmed, or waiting for the payOS payment until
    // paymentDueAt).
    public void AttachReplacement(Order replacement, DateTimeOffset? paymentDueAt)
    {
        Ensure(ExchangeStatus.Approved);
        if (!OneTrip || ReplacementOrderId is not null) throw new DomainException("Only a one-trip exchange gets its replacement on approval, once.");
        if (replacement.Id == OrderId || replacement.StoreId != StoreId || replacement.FarmerProfileId != FarmerProfileId
            || replacement.TotalAmount != ReplacementAmount || replacement.FulfillmentType != FulfillmentType.Delivery)
            throw new DomainException("The replacement order must match this exchange.");
        ReplacementOrderId = replacement.Id; PaymentDueAt = paymentDueAt;
    }
    public void MarkPaymentReminded(DateTimeOffset at)
    {
        Ensure(ExchangeStatus.Approved);
        PaymentRemindedAt = at;
    }
    // Door: the staff member on the call accepted the old goods; the new goods were handed over.
    public void CompleteAtDoor(Guid decidedBy, string reference, DateTimeOffset at)
    {
        Ensure(ExchangeStatus.Approved);
        if (!OneTrip || ReplacementOrderId is null) throw new DomainException("Only a one-trip exchange is completed at the door.");
        DoorDecidedBy = decidedBy == Guid.Empty ? throw new DomainException("Name the staff member who decided.") : decidedBy;
        SettlementReference = Guard.NotNullOrWhiteSpace(reference);
        CompletedAt = at; Status = ExchangeStatus.Completed;
    }
    // Door: something failed the check, so nothing was exchanged (all or nothing).
    public void RefuseAtDoor(Guid decidedBy, string reason, string proofUrl)
    {
        Ensure(ExchangeStatus.Approved);
        if (!OneTrip) throw new DomainException("Only a one-trip exchange is refused at the door.");
        DoorDecidedBy = decidedBy == Guid.Empty ? throw new DomainException("Name the staff member who decided.") : decidedBy;
        DoorFailureReason = Guard.NotNullOrWhiteSpace(reason).Trim();
        DoorProofUrl = Guard.NotNullOrWhiteSpace(proofUrl);
        Status = ExchangeStatus.Rejected;
    }
    public void RejectAfterInspection(SalesReturn salesReturn)
    {
        Ensure(ExchangeStatus.Received);
        if (salesReturn.Id != SalesReturnId || salesReturn.Status != AgriSage.Domain.Features.Returns.Enums.SalesReturnStatus.Rejected)
            throw new DomainException("The linked return must have a rejected inspection.");
        Status = ExchangeStatus.Rejected;
    }
    public void FinishInspection(decimal credit)
    {
        Ensure(ExchangeStatus.Received); Difference = ReplacementAmount - Guard.NonNegativeMoney(credit);
        Status = ExchangeStatus.ReadyToComplete;
    }
    public void Complete(Order replacement, decimal confirmedDifference, string reference, DateTimeOffset at)
    {
        Ensure(ExchangeStatus.ReadyToComplete);
        // IN_STORE hands the replacement over now; AT_HOME settles first and delivers it later (confirmed, or waiting for
        // the Farmer's payment of the difference).
        var handedOver = Method == ExchangeMethod.InStore
            ? replacement.Status == OrderStatus.Completed
            : replacement.FulfillmentType == FulfillmentType.Delivery
              && replacement.Status is OrderStatus.PendingConfirmation or OrderStatus.Confirmed;
        if (replacement.Id == OrderId || !handedOver || replacement.StoreId != StoreId
            || replacement.FarmerProfileId != FarmerProfileId || replacement.TotalAmount != ReplacementAmount || Difference != confirmedDifference)
            throw new DomainException("The completed replacement and confirmed settlement must match this exchange.");
        SettlementReference = Guard.NotNullOrWhiteSpace(reference);
        ReplacementOrderId = replacement.Id; CompletedAt = at; Status = ExchangeStatus.Completed;
    }
    public void CompleteCounterHandover(Order replacement, decimal difference, string reference, DateTimeOffset at)
    {
        Ensure(ExchangeStatus.ReadyToComplete);
        if (Method != ExchangeMethod.InStore || OneTrip || replacement.Status != OrderStatus.Confirmed
            || replacement.FulfillmentType != FulfillmentType.Pickup || replacement.StoreId != StoreId
            || replacement.FarmerProfileId != FarmerProfileId || replacement.Id == OrderId
            || replacement.TotalAmount != ReplacementAmount || difference != Difference)
            throw new DomainException("The counter replacement must match the inspected exchange.");
        SettlementReference = Guard.NotNullOrWhiteSpace(reference);
        ReplacementOrderId = replacement.Id; CompletedAt = at; Status = ExchangeStatus.Completed;
    }
    protected override void EnsureCanBeDeleted() => throw new DomainException("Exchange history must be preserved; cancel the request instead.");

    private void Ensure(params ExchangeStatus[] allowed)
    {
        if (!allowed.Contains(Status)) throw new DomainException($"Exchange is {Status}; this action is not allowed.");
    }
}
