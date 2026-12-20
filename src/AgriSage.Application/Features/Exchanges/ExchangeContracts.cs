using AgriSage.Application.Common;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Common.Validators;
using AgriSage.Application.Features.Returns;
using AgriSage.Application.Features.Orders;
using AgriSage.Domain.Features.Exchanges.Entities;
using FluentValidation;

namespace AgriSage.Application.Features.Exchanges;

public sealed record ReplacementRequest(Guid StoreProductId, Guid ProductPackagingId, long Quantity);
public sealed record CounterExchangeReplacementsRequest(IReadOnlyList<ReplacementRequest> Replacements);
// The Farmer's bank details for a refund by transfer (AT_HOME only). Personal data: detail responses only, never logged.
public sealed record ExchangeRefundBankRequest(string BankName, string AccountNumber, string AccountHolder);
// method IN_STORE (default) or AT_HOME; AT_HOME takes exactly one of pickupAddressId / pickupAddress and a refundMethod
// (CASH_ON_DELIVERY default, BANK_TRANSFER with refundBank). EXCHANGES.md, exchange at home.
public sealed record CreateExchangeRequest(Guid OrderId, Guid RequestKey, string Reason,
    IReadOnlyList<ReturnItemRequest> Items, IReadOnlyList<ReplacementRequest> Replacements,
    string? Method = null, Guid? PickupAddressId = null, DeliveryAddressRequest? PickupAddress = null,
    string? RefundMethod = null, ExchangeRefundBankRequest? RefundBank = null, string? EvidenceImageUrl = null);
public sealed record CheckExchangeReplacementsRequest(Guid OrderId, IReadOnlyList<ReplacementRequest> Replacements);
// Staff switch IN_STORE ↔ AT_HOME, or change the refund choice of an AT_HOME exchange, before the goods are collected.
// Switching to AT_HOME needs the address; staying AT_HOME keeps the address (switch to IN_STORE and back to move it).
public sealed record ExchangeMethodRequest(string Method, Guid? PickupAddressId = null, DeliveryAddressRequest? PickupAddress = null,
    string? RefundMethod = null, ExchangeRefundBankRequest? RefundBank = null);
public sealed record ExchangeLotRequest(Guid ReplacementItemId, Guid InventoryLotId, long BaseQuantity);
// IN_STORE requires lots; AT_HOME has no lots and requires refundProofUrl for a bank transfer refund.
// settlementReference is optional for both methods (default: the replacement order number).
public sealed record CompleteExchangeRequest(decimal ConfirmedDifference, string? SettlementReference = null,
    IReadOnlyList<ExchangeLotRequest>? Lots = null, string? RefundProofUrl = null);
public sealed record ExchangeListRequest : PaginationRequest
{
    public Guid? OrderId { get; init; }
    public string? Status { get; init; }
    public string? Search { get; init; }
}
public sealed record ExchangeLineResponse(Guid Id, Guid StoreProductId, Guid ProductPackagingId, string ProductName,
    string PackagingName, long Quantity, long BaseQuantity, decimal UnitPrice, decimal LineTotal);
public sealed record ExchangeOriginalItemResponse(Guid OrderItemId, string ProductName, string PackagingName, Guid? StoreProductId = null);
// ActorId / ActorName: staff views only (the Farmer's view hides who acted).
public sealed record ExchangeHistoryResponse(string Action, DateTimeOffset OccurredAt, Guid? ActorId, string? Reason,
    string? ActorName = null);
public sealed record ExchangeRefundBankResponse(string BankName, string AccountNumber, string AccountHolder);
// The replacement order after settlement: an AT_HOME one waits for the difference (remainingToPay > 0) and the delivery.
public sealed record ExchangeReplacementResponse(Guid OrderId, string OrderNumber, string OrderStatus, string FulfillmentType,
    decimal RemainingToPay);
public sealed record ExchangeListItem(Guid Id, Guid OrderId, string OrderNumber, string ReturnNumber, string CustomerName,
    string Status, decimal ReplacementAmount, decimal? Difference, DateTimeOffset CreatedAt, decimal? CounterOutstanding = null);
public sealed record ExchangeSummaryResponse(decimal ReceivedAmount, decimal RefundedAmount, decimal NetReceivedAmount);
public sealed record ExchangeListResponse(IReadOnlyList<ExchangeListItem> Items, int Page, int PageSize,
    long TotalCount, ExchangeSummaryResponse Summary)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)((TotalCount + PageSize - 1) / PageSize);
}
public sealed record ExchangeResponse(Guid Id, Guid OrderId, string OrderNumber, string Status, string Reason,
    decimal ReplacementAmount, decimal? Difference, Guid? ReplacementOrderId, string? ReplacementOrderNumber, string? SettlementReference,
    DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, SalesReturnResponse Return,
    IReadOnlyList<ExchangeOriginalItemResponse> OriginalItems, IReadOnlyList<ExchangeLineResponse> Replacements, IReadOnlyList<ExchangeHistoryResponse> History,
    string Method = "IN_STORE", string? RefundMethod = null, ExchangeRefundBankResponse? RefundBank = null,
    ExchangeReplacementResponse? Replacement = null, ExchangeOneTripResponse? Settlement = null, bool CounterInspectionPending = false,
    bool DeferredCounterSettlement = false, decimal? CounterOutstanding = null);
// 2026-12-07. originalSettlement CREDIT / ONLINE / CASH (null for exchanges made before). oneTrip: exchange at home in one
// visit; paymentDueAt: the payOS deadline of a positive difference; doorDecidedByName / doorFailureReason: the video-call
// decision at the door (doorProofUrl for staff only); transferDue: refund still to transfer by the store; cashAtDoor: cash
// the driver hands over.
public sealed record ExchangeOneTripResponse(bool OneTrip, string? OriginalSettlement, DateTimeOffset? PaymentDueAt,
    string? DoorDecidedByName, string? DoorFailureReason, string? DoorProofUrl, decimal TransferDue, decimal CashAtDoor);
// The store's transfer of a one-trip exchange refund: transfer screenshot required, reference optional.
public sealed record CompleteExchangeRefundRequest(string? SettlementReference, string RefundProofUrl);

public sealed class CreateExchangeRequestValidator : AbstractValidator<CreateExchangeRequest>
{
    public CreateExchangeRequestValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty(); RuleFor(x => x.RequestKey).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000);
        RuleFor(x => x.EvidenceImageUrl).MaximumLength(1000);
        RuleFor(x => x.Items).NotEmpty().Must(x => x == null || x.Count <= 100);
        RuleForEach(x => x.Items).NotNull().SetValidator(new ReturnItemRequestValidator());
        RuleFor(x => x.Replacements).NotNull().Must(x => x == null || x.Count <= 100)
            .Must(x => x == null || x.All(i => i != null) && x.Select(i => (i.StoreProductId, i.ProductPackagingId)).Distinct().Count() == x.Count);
        RuleFor(x => x.Replacements).NotEmpty().When(x => x.Method == "AT_HOME");
        RuleForEach(x => x.Replacements).NotNull().ChildRules(i =>
        {
            i.RuleFor(x => x.StoreProductId).NotEmpty(); i.RuleFor(x => x.ProductPackagingId).NotEmpty();
            i.RuleFor(x => x.Quantity).InclusiveBetween(1, OrderItemRequestValidator.MaxQuantity);
        });
        Include(new ExchangeMethodRules<CreateExchangeRequest>(x => x.Method, x => x.PickupAddressId, x => x.PickupAddress,
            x => x.RefundMethod, x => x.RefundBank, addressRequiredForAtHome: true));
    }
}
public sealed class CounterExchangeReplacementsRequestValidator : AbstractValidator<CounterExchangeReplacementsRequest>
{
    public CounterExchangeReplacementsRequestValidator()
    {
        RuleFor(x => x.Replacements).NotNull().Must(x => x == null || x.Count <= 100)
            .Must(x => x == null || x.All(i => i != null) && x.Select(i => (i.StoreProductId, i.ProductPackagingId)).Distinct().Count() == x.Count);
        RuleForEach(x => x.Replacements).NotNull().ChildRules(i => {
            i.RuleFor(x => x.StoreProductId).NotEmpty(); i.RuleFor(x => x.ProductPackagingId).NotEmpty();
            i.RuleFor(x => x.Quantity).InclusiveBetween(1, OrderItemRequestValidator.MaxQuantity);
        });
    }
}
public sealed class CheckExchangeReplacementsRequestValidator : AbstractValidator<CheckExchangeReplacementsRequest>
{
    public CheckExchangeReplacementsRequestValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty();
        RuleFor(x => x.Replacements).NotEmpty().Must(x => x == null || x.Count <= 100)
            .Must(x => x == null || x.All(i => i != null) && x.Select(i => (i.StoreProductId, i.ProductPackagingId)).Distinct().Count() == x.Count);
        RuleForEach(x => x.Replacements).NotNull().ChildRules(i =>
        {
            i.RuleFor(x => x.StoreProductId).NotEmpty(); i.RuleFor(x => x.ProductPackagingId).NotEmpty();
            i.RuleFor(x => x.Quantity).InclusiveBetween(1, OrderItemRequestValidator.MaxQuantity);
        });
    }
}
public sealed class ExchangeMethodRequestValidator : AbstractValidator<ExchangeMethodRequest>
{
    public ExchangeMethodRequestValidator()
    {
        RuleFor(x => x.Method).NotEmpty();
        // Staying AT_HOME may omit the address (it keeps the current one); the service decides when it is required.
        Include(new ExchangeMethodRules<ExchangeMethodRequest>(x => x.Method, x => x.PickupAddressId, x => x.PickupAddress,
            x => x.RefundMethod, x => x.RefundBank, addressRequiredForAtHome: false));
    }
}
// Shared rules of the method fields on create and on a method change.
public sealed class ExchangeMethodRules<T> : AbstractValidator<T>
{
    public ExchangeMethodRules(Func<T, string?> method, Func<T, Guid?> addressId, Func<T, DeliveryAddressRequest?> address,
        Func<T, string?> refund, Func<T, ExchangeRefundBankRequest?> bank, bool addressRequiredForAtHome)
    {
        bool AtHome(T x) => EnumText.TryParse<ExchangeMethod>(method(x), out var m) && m == ExchangeMethod.AtHome;
        RuleFor(x => method(x)).Must(v => v == null || EnumText.TryParse<ExchangeMethod>(v, out _))
            .WithName("method").WithMessage("Method is IN_STORE or AT_HOME.");
        RuleFor(x => refund(x)).Must(v => v == null || EnumText.TryParse<ExchangeRefundMethod>(v, out _))
            .WithName("refundMethod").WithMessage("Refund method is CASH_ON_DELIVERY or BANK_TRANSFER.");
        RuleFor(x => addressId(x)).NotEqual(Guid.Empty).WithName("pickupAddressId");
        RuleFor(x => x).Must(x => addressId(x) is null && address(x) is null && refund(x) is null && bank(x) is null)
            .When(x => !AtHome(x)).WithName("method").WithMessage("An in-store exchange has no pickup address or refund method.");
        RuleFor(x => x).Must(x => (addressId(x) is null) != (address(x) is null))
            .When(x => AtHome(x) && (addressRequiredForAtHome || addressId(x) is not null || address(x) is not null))
            .WithName("pickupAddress").WithMessage("An exchange at home needs exactly one pickup address.");
        RuleFor(x => address(x)!).SetValidator(new DeliveryAddressRequestValidator()).When(x => address(x) is not null)
            .OverridePropertyName("pickupAddress");
        RuleFor(x => address(x)!.RecipientPhone).Must(v => ContactNormalizer.TryNormalizePhone(v, out _))
            .When(x => address(x) is not null).WithName("pickupAddress.recipientPhone")
            .WithMessage("A valid Vietnamese mobile number is required.");
        RuleFor(x => bank(x)).NotNull().When(x => AtHome(x) && IsBankTransfer(refund(x)))
            .WithName("refundBank").WithMessage("A refund by bank transfer needs the bank name, account number and holder.");
        RuleFor(x => bank(x)).Null().When(x => !IsBankTransfer(refund(x)))
            .WithName("refundBank").WithMessage("Bank details are only kept for a refund by bank transfer.");
        RuleFor(x => bank(x)!).ChildRules(b =>
        {
            b.RuleFor(v => v.BankName).NotEmpty().MaximumLength(100);
            b.RuleFor(v => v.AccountNumber).NotEmpty().Matches("^[0-9]{6,30}$")
                .WithMessage("The account number has 6 to 30 digits.");
            b.RuleFor(v => v.AccountHolder).NotEmpty().MaximumLength(150);
        }).When(x => bank(x) is not null).OverridePropertyName("refundBank");
    }
    private static bool IsBankTransfer(string? v) =>
        EnumText.TryParse<ExchangeRefundMethod>(v, out var r) && r == ExchangeRefundMethod.BankTransfer;
}
public sealed class CompleteExchangeRequestValidator : AbstractValidator<CompleteExchangeRequest>
{
    public CompleteExchangeRequestValidator()
    {
        RuleFor(x => x.ConfirmedDifference).Must(v => AgriSage.Domain.Common.CostRounding.IsMoney(v) && v >= -9999999999999999.99m && v <= 9999999999999999.99m);
        // The reference is optional for both methods; the service defaults it to the replacement order number.
        // IN_STORE still requires actual lots. Sent but blank references / empty lot lists stay invalid.
        RuleFor(x => x.SettlementReference).Must(v => v == null || !string.IsNullOrWhiteSpace(v))
            .WithMessage("The settlement reference cannot be blank.").MaximumLength(200);
        RuleFor(x => x.RefundProofUrl).MaximumLength(1000);
        RuleFor(x => x.Lots).Must(x => x == null || x.Count > 0).WithMessage("Choose at least one lot.")
            .Must(x => x == null || x.Count <= 1000)
            .Must(x => x == null || x.All(i => i != null) && x.Select(i => (i.ReplacementItemId, i.InventoryLotId)).Distinct().Count() == x.Count);
        RuleForEach(x => x.Lots).NotNull().ChildRules(i =>
        {
            i.RuleFor(x => x.ReplacementItemId).NotEmpty(); i.RuleFor(x => x.InventoryLotId).NotEmpty();
            i.RuleFor(x => x.BaseQuantity).GreaterThan(0);
        });
    }
}
public sealed class CompleteExchangeRefundRequestValidator : AbstractValidator<CompleteExchangeRefundRequest>
{
    public CompleteExchangeRefundRequestValidator()
    {
        RuleFor(x => x.SettlementReference).MaximumLength(200);
        RuleFor(x => x.RefundProofUrl).NotEmpty().MaximumLength(1000);
    }
}
public sealed class ExchangeListRequestValidator : AbstractValidator<ExchangeListRequest>
{
    public ExchangeListRequestValidator()
    {
        Include(new PaginationRequestValidator()); RuleFor(x => x.OrderId).NotEqual(Guid.Empty);
        RuleFor(x => x.Search).MaximumLength(100);
        RuleFor(x => x.Status).Must(v => EnumText.TryParse<ExchangeStatus>(v, out _)).When(x => !string.IsNullOrEmpty(x.Status));
    }
}
