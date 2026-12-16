namespace AgriSage.Domain.Features.Debt.Enums;

public enum DebtTransactionType
{
    CreditSale,
    Payment,
    AdjustmentIn,
    AdjustmentOut,
    Return,
    Reversal,

    // In-term interest of a month that began, and interest of overdue days. Both add to what the customer owes.
    Interest,
    OverdueInterest
}
