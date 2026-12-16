namespace AgriSage.Domain.Features.Debt.Enums;

// How a customer pays a credit purchase back (policy of 2026-12-15): once at the end of the month, in equal monthly
// instalments, or once when the crop season ends.
public enum CreditPlanType
{
    EndOfMonth,
    Installments,
    SeasonEnd
}
