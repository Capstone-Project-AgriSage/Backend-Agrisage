using AgriSage.Domain.Common;

namespace AgriSage.Domain.Features.Payments.Entities;

// The debt entries a farmer chose to pay with one payOS link. The money only arrives later (webhook), so the choice is
// kept here and applied exactly as chosen once the payment is PAID; with no rows the oldest due date is paid first.
public sealed class PaymentDebtSelection : BaseEntity
{
    private PaymentDebtSelection() { }

    public PaymentDebtSelection(Guid paymentId, Guid debtEntryId, decimal amount)
    {
        PaymentId = paymentId;
        DebtEntryId = debtEntryId;
        Amount = Guard.PositiveMoney(amount);
    }

    public Guid PaymentId { get; private set; }
    public Guid DebtEntryId { get; private set; }
    public decimal Amount { get; private set; }
}
