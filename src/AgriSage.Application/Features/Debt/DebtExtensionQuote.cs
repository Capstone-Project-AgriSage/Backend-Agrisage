using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;

namespace AgriSage.Application.Features.Debt;

public sealed record DebtExtensionPreviewRequest(bool? ChargeInterest, DateOnly? NewDueDate = null, int? Months = null,
    bool Rollover = false, Guid? TargetCropSeasonId = null);

public sealed record DebtExtensionQuote(DateOnly AsOf, DateOnly OldDueDate, DateOnly NewDueDate, decimal Outstanding,
    decimal AccruedInterest, decimal UpcomingBefore, decimal UpcomingAfter, int ChangedCount, bool ChargeInterest,
    Guid? TargetCropSeasonId = null)
{
    // The same computation runs on detached entries for preview and under the farmer lock before a write.
    // Only the earning window changes here. The caller records the date change and its audit action.
    internal static DebtExtensionQuote Prepare(DebtEntry entry, IReadOnlyList<DebtEntry> purchase,
        DateOnly today, DateOnly due, bool? charge, int? months = null, Guid? target = null,
        DebtExtensionQuote? expected = null)
    {
        if (entry.Status is DebtEntryStatus.Paid or DebtEntryStatus.Cancelled || entry.OutstandingAmount <= 0)
            throw new AgriSage.Domain.Common.Exceptions.DomainException("Khoản nợ đã đóng, vui lòng tải lại.");
        if (months is not null && (months is < 1 or > 3 || entry.PlanType != CreditPlanType.Installments))
            throw new BusinessRuleException("Chỉ giãn lịch trả góp từ 1 đến 3 tháng.");
        var open = purchase.Where(e => e.OutstandingAmount > 0 && e.Status != DebtEntryStatus.Cancelled).ToList();
        var changed = months.HasValue ? open : new List<DebtEntry> { entry };
        if (changed.Any(e => e.Status == DebtEntryStatus.Disputed) && entry.MonthlyInterestRate > 0)
            throw new BusinessRuleException("Vui lòng xử lý khiếu nại trước khi gia hạn khoản có lãi.");
        if (due > entry.DueDate && entry.MonthlyInterestRate > 0 && charge is null)
            throw new BusinessRuleException("Cần xác nhận cách tính lãi trong thời gian gia hạn.");
        var earning = purchase.Where(e => e.Status is not (DebtEntryStatus.Cancelled or DebtEntryStatus.Disputed)).ToList();
        decimal Upcoming(bool after)
        {
            if (entry.MonthlyInterestRate is not > 0 || entry.ReceivedOn is not { } received) return 0;
            var balances = earning.Select(e =>
            {
                var balance = e.BalanceForInterest();
                if (!after || !changed.Contains(e)) return balance;
                return balance with { DueDate = months is { } n ? e.DueDate.AddMonths(n) : due };
            }).ToList();
            return CreditInterest.Upcoming(entry.Terms!, received, balances, today).Values.Sum();
        }
        var before = Upcoming(false);
        if (due > entry.DueDate)
            foreach (var part in changed.Where(e => e.MonthlyInterestRate > 0))
            {
                if (charge == true) part.ResumeAfterCurrentDueDate();
                else part.StopInterestAfter(part.DueDate);
            }
        var quote = new DebtExtensionQuote(today, entry.DueDate, due, open.Sum(e => e.OutstandingAmount),
            open.Sum(e => e.InterestOutstanding + e.OverdueInterestOutstanding), before, Upcoming(true),
            changed.Count, charge == true, target);
        if (expected != null && expected != quote)
            throw new ConflictException("Số tiền hoặc hạn trả đã thay đổi. Vui lòng xem trước lại.");
        return quote;
    }
}
