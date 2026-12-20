using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Debt.Enums;

namespace AgriSage.Domain.Features.Debt;

// One payment of a schedule, with the interest due when every payment is made on its due date.
public sealed record PlannedInstallment(int Number, DateOnly DueDate, decimal OpeningPrincipal, decimal Principal, decimal Interest)
{
    public decimal Total => Principal + Interest;
}

// The principal still unpaid of one payment of a purchase. Deferred: monthly interest that principal already earned but that
// is charged in a later month, because the interest of a purchase is spread evenly. EarnsUntil: the payment earns no monthly
// interest after this day even when it is due later (the owner moved it later without interest, 2026-12-18).
public sealed record InstallmentBalance(int Number, DateOnly DueDate, decimal Principal, decimal Deferred = 0, DateOnly? EarnsUntil = null, IReadOnlyList<DateOnly>? ExemptMonthStarts = null)
{
    // The day monthly interest stops for this payment: its due date, or the earlier EarnsUntil.
    public DateOnly EarningEnds => EarnsUntil is { } end && end < DueDate ? end : DueDate;
}

// In-term interest of a month that began: whole dong, counted once for the whole purchase.
public sealed record MonthInterest(int Month, DateOnly BeganOn, decimal Amount);

// Interest of the days one payment is late. Amount is NOT rounded: the ledger adds it up and rounds the running total, so
// a daily run and a single run over the same days post the same money.
public sealed record OverdueInterest(int Number, int Days, decimal Amount);

// Deferred: the new deferred interest by payment number, to be given back at the next accrual.
public sealed record AccruedInterest(IReadOnlyList<MonthInterest> Months, IReadOnlyList<OverdueInterest> Overdue,
    IReadOnlyDictionary<int, decimal> Deferred);

// The only place that computes due dates, schedules and interest of credit purchases. All interest is simple: it is taken
// on unpaid principal, never on interest.
public static class CreditInterest
{
    // Overdue interest is counted by day; a month is 30 days.
    public const int DaysPerMonth = 30;

    // Goods received from this day on are due at the end of the next month (EndOfMonth plan).
    public const int NextMonthFromDay = 21;

    public static DateOnly EndOfMonthDueDate(DateOnly receivedOn, int cutoffDay = NextMonthFromDay - 1)
    {
        var month = receivedOn.Day > cutoffDay ? receivedOn.AddMonths(1) : receivedOn;
        return new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
    }

    // Month m begins the day after m - 1 whole months, so paying on the monthly due date costs no further month.
    public static DateOnly MonthBegins(DateOnly receivedOn, int month) => receivedOn.AddMonths(month - 1).AddDays(1);

    // The payments of a purchase received on a day. Principal is split into equal whole dong; the last payment takes the
    // remainder. seasonDue is needed only by the SeasonEnd plan.
    public static IReadOnlyList<PlannedInstallment> Schedule(CreditTerms terms, decimal principal, DateOnly receivedOn, DateOnly? seasonDue = null)
    {
        Guard.PositiveMoney(principal);
        switch (terms.Plan)
        {
            case CreditPlanType.EndOfMonth:
                return [new(1, EndOfMonthDueDate(receivedOn, terms.Rules.CutoffDay), principal, principal, 0)];
            case CreditPlanType.SeasonEnd:
                if (seasonDue is not { } due || due < receivedOn)
                    throw new DomainException("A season-end purchase needs a season that is due on or after the day the goods are received.");
                var interest = Accrue(terms, receivedOn, [new(1, due, principal)], receivedOn, due).Months.Sum(m => m.Amount);
                return [new(1, due, principal, principal, interest)];
        }

        var each = decimal.Floor(principal / terms.Installments);
        if (each < 1) throw new DomainException("The purchase is too small to split into instalments.");
        var balances = Enumerable.Range(1, terms.Installments).Select(number => new InstallmentBalance(number, receivedOn.AddMonths(number),
            number == terms.Installments ? principal - each * (number - 1) : each)).ToList();
        // The interest is what the ledger posts when every payment is made on its due date.
        var monthly = Upcoming(terms, receivedOn, balances, receivedOn);
        return balances.Select(b => new PlannedInstallment(b.Number, b.DueDate, balances.Where(o => o.Number >= b.Number).Sum(o => o.Principal),
            b.Principal, monthly[b.Number])).ToList();
    }

    // Monthly interest still to come after `through`, by payment number, when every payment is made on its due date from now
    // on. A payment already late is taken as paid now: its own monthly interest has ended.
    public static IReadOnlyDictionary<int, decimal> Upcoming(CreditTerms terms, DateOnly receivedOn,
        IReadOnlyCollection<InstallmentBalance> balances, DateOnly through)
    {
        var interest = balances.ToDictionary(b => b.Number, _ => 0m);
        var left = balances.Select(b => b.DueDate <= through ? b with { Principal = 0 } : b).ToList();
        foreach (var payment in left.Where(b => b.Principal > 0).OrderBy(b => b.DueDate).ThenBy(b => b.Number).ToList())
        {
            var accrued = Accrue(terms, receivedOn, left, through, payment.DueDate);
            interest[payment.Number] = accrued.Months.Sum(m => m.Amount);
            left = left.Select(b => b with { Principal = b.Number == payment.Number ? 0 : b.Principal, Deferred = accrued.Deferred[b.Number] }).ToList();
            through = payment.DueDate;
        }

        return interest;
    }

    // Interest of the days after `through` up to and including `today`. The balances must not have changed in between:
    // the caller accrues before it posts a payment, a return or a new due date. An overdue payment gains overdue interest
    // INSTEAD of the monthly interest; the payments not yet due keep theirs.
    //
    // Monthly interest is earned on the unpaid principal (1 % of what is owed that month) but charged evenly: each payment's
    // whole interest is spread over all interest months of the purchase (decided 2026-12-16). So a payment made on time goes on
    // being charged its deferred part, and the months of a purchase paid on time all cost the same. Never more is charged than
    // was earned. What is still deferred when a payment is made before its last month, or when the whole purchase is paid, is
    // not charged. Give every payment of the purchase, the paid ones too.
    //
    // A payment with EarnsUntil (moved later without interest for the added months, 2026-12-18) earns as if it were still due
    // on that day; overdue interest still runs from its actual due date.
    public static AccruedInterest Accrue(CreditTerms terms, DateOnly receivedOn, IReadOnlyCollection<InstallmentBalance> balances,
        DateOnly through, DateOnly today)
    {
        var months = new List<MonthInterest>();
        var overdue = new List<OverdueInterest>();
        var deferred = balances.ToDictionary(b => b.Number, b => b.Deferred);
        var open = balances.Where(b => b.Principal > 0).OrderBy(b => b.Number).ToList();
        if (open.Count == 0 || today <= through) return new(months, overdue, deferred);

        if (terms.MonthlyRate > 0)
        {
            var lastDue = open.Max(b => b.DueDate);
            var until = lastDue < today ? lastDue : today;
            var spread = Math.Max(1, terms.Installments - terms.InterestFreeMonths);
            for (var month = terms.InterestFreeMonths + 1; MonthBegins(receivedOn, month) is var begins && begins <= until; month++)
            {
                if (begins <= through) continue;
                decimal charged = 0;
                foreach (var balance in balances)
                {
                    var waiting = deferred[balance.Number];
                    decimal share;
                    if (balance.EarningEnds < begins || balance.ExemptMonthStarts?.Contains(begins) == true)
                        share = waiting / Math.Max(1, terms.InterestFreeMonths + spread - month + 1);
                    else if (balance.Principal == 0)
                    {
                        deferred[balance.Number] = 0; // paid ahead: it costs nothing more
                        continue;
                    }
                    else
                    {
                        var earned = balance.Principal * terms.MonthlyRate / 100m;
                        waiting += earned;
                        var interestMonths = MonthsBegun(receivedOn, balance.EarningEnds) - terms.InterestFreeMonths
                            - (balance.ExemptMonthStarts?.Count(day => day >= MonthBegins(receivedOn, terms.InterestFreeMonths + 1)
                                && day <= balance.EarningEnds) ?? 0);
                        share = Math.Min(waiting, earned * Math.Min(interestMonths, spread) / spread);
                    }

                    share = decimal.Round(share, 6, MidpointRounding.AwayFromZero);
                    charged += share;
                    deferred[balance.Number] = waiting - share;
                }

                // The shares are cut at 6 decimals; without the first rounding that could move a half dong either way.
                var amount = CostRounding.RoundMoney(decimal.Round(charged, 3, MidpointRounding.AwayFromZero));
                if (amount > 0) months.Add(new(month, begins, amount));
            }
        }

        if (terms.OverdueMonthlyRate > 0)
            foreach (var balance in open)
            {
                var from = balance.DueDate > through ? balance.DueDate : through;
                var days = today.DayNumber - from.DayNumber;
                if (days > 0)
                    overdue.Add(new(balance.Number, days, balance.Principal * terms.OverdueMonthlyRate * days / (100m * DaysPerMonth)));
            }

        return new(months, overdue, deferred);
    }

    private static int MonthsBegun(DateOnly receivedOn, DateOnly day)
    {
        var month = (day.Year - receivedOn.Year) * 12 + day.Month - receivedOn.Month + 1;
        return MonthBegins(receivedOn, month) <= day ? month : month - 1;
    }
}
