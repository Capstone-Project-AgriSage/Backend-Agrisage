using AgriSage.Application.Common;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Returns;
using AgriSage.Domain.Features.Payments.Enums;

namespace AgriSage.Application.Features.Payments;

// FLOW_1 §5 and api-flows README §2 (PaymentResponse is shared with L2 and L3).
public sealed record DebtAllocationInput(Guid DebtEntryId, decimal Amount);

// PaymentContext: ORDER_PAYMENT (orderId required) or DEBT_REPAYMENT (farmerProfileId required). Cash is received by the
// caller, so the payment is created PAID and fully allocated in one step.
public sealed record CashPaymentRequest(
    string PaymentContext,
    decimal Amount,
    Guid? OrderId = null,
    Guid? FarmerProfileId = null,
    IReadOnlyList<DebtAllocationInput>? DebtAllocations = null,
    string? Note = null, Guid? OperationKey = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? ExpectedVersion = null);

public sealed record CancelPaymentRequest(string? Reason = null);

// Search: payment number. FromDate/ToDate: Vietnam days on initiatedAt.
public sealed record PaymentListRequest : PaginationRequest
{
    public string? PaymentContext { get; init; }

    public string? PaymentMethod { get; init; }

    public string? Status { get; init; }

    public Guid? OrderId { get; init; }

    public Guid? FarmerProfileId { get; init; }

    public DateOnly? FromDate { get; init; }

    public DateOnly? ToDate { get; init; }

    // A4: by the day the money was confirmed, as the debt dashboard counts "Thu nợ hôm nay / tháng này" (FromDate/ToDate
    // filter by the day the payment was started).
    public DateOnly? ConfirmedFrom { get; init; }

    public DateOnly? ConfirmedTo { get; init; }

    public string? Search { get; init; }
}

// Count and amount of every payment the list's filters select (paging ignored).
public sealed record PaymentListSummary(long Count, decimal Amount);

public sealed record MyPaymentListRequest : PaginationRequest
{
    public string? Status { get; init; }
}

public sealed record PaymentAllocationResponse(
    Guid Id,
    string AllocationType,
    Guid? OrderId,
    string? OrderNumber,
    Guid? DebtEntryId,
    string? EntryNumber,
    decimal AllocatedAmount,
    decimal PrepaymentConsumedAmount,
    string Status,
    DateTimeOffset AllocatedAt,
    string? ReversalReason = null);

public sealed record PaymentResponse(
    Guid Id,
    string PaymentNumber,
    string PaymentContext,
    string PaymentMethod,
    decimal Amount,
    string Currency,
    string Status,
    Guid? PayerFarmerProfileId,
    string? PayerName,
    string? ConfirmationSource,
    Guid? ConfirmedBy,
    DateTimeOffset? ConfirmedAt,
    string? CheckoutUrl,
    long? ProviderOrderCode,
    DateTimeOffset InitiatedAt,
    DateTimeOffset? FailedAt,
    DateTimeOffset? CancelledAt,
    string? Note,
    decimal UnallocatedAmount,
    IReadOnlyList<PaymentAllocationResponse> Allocations, string? Reference = null, string? BankTransactionCode = null, string? ProofFileUrl = null,
    // What the customer still owed right after this repayment, from the ledger (a receipt printed again shows the same figure).
    decimal? DebtBalanceAfter = null);

public sealed record PaymentListItem(
    Guid Id,
    string PaymentNumber,
    string PaymentContext,
    string PaymentMethod,
    decimal Amount,
    string Status,
    string? PayerName,
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset InitiatedAt, string? ConfirmedByName = null);

// RemainingToPay = order total − paid (never below 0). Refunds = refunds of the order's cancellation (managed by F4.5).
public sealed record OrderPaymentSummary(
    Guid OrderId,
    decimal OrderTotal,
    decimal PaidAmount,
    decimal AvailablePrepayment,
    decimal ConsumedPrepayment,
    decimal RemainingToPay,
    IReadOnlyList<PaymentListItem> Payments,
    IReadOnlyList<RefundResponse> Refunds, bool CanCollectExchangeDifference = false);

// payment_method / confirmation_source as stored (PAYOS, PAYOS_WEBHOOK), which EnumText would split as PAY_OS.
public static class PaymentText
{
    public static string Format(PaymentMethod method) => method == PaymentMethod.PayOs ? "PAYOS" : EnumText.Format(method);

    public static string Format(PaymentConfirmationSource source) =>
        source == PaymentConfirmationSource.PayOsWebhook ? "PAYOS_WEBHOOK" : EnumText.Format(source);

    public static bool TryParseMethod(string? text, out PaymentMethod method)
    {
        switch (text?.Trim().ToUpperInvariant())
        {
            case "CASH":
                method = PaymentMethod.Cash;
                return true;
            case "PAYOS":
                method = PaymentMethod.PayOs;
                return true;
            case "BANK_TRANSFER":
                method = PaymentMethod.BankTransfer;
                return true;
            default:
                method = default;
                return false;
        }
    }
}
