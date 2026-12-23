using System.Globalization;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Debt;
using AgriSage.Domain.Common;
using AgriSage.Domain.Features.Debt;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Orders.Entities;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Credit;

// How a credit order is paid, chosen by the customer. Plan: END_OF_MONTH / INSTALLMENTS / SEASON_END; Installments only for
// INSTALLMENTS. TermsAccepted: the customer ticked "Tôi đồng ý" (at the counter the staff read the terms and tick).
// TermsKey: from the quote the customer saw. The server always applies its own rates; a key that no longer matches them means
// the customer agreed to something else, so the order is refused until the new terms are shown.
public sealed record CreditPlanChoice(string Plan, int? Installments = null, bool TermsAccepted = false, string? TermsKey = null);

public sealed record CreditPaymentResponse(int Number, DateOnly DueDate, decimal Principal, decimal Interest, decimal Total);

// UnavailableReason: AMOUNT_TOO_SMALL (an instalment would be below the minimum) or NO_OPEN_SEASON.
public sealed record CreditPlanOption(string Plan, int Installments, bool Available, string? UnavailableReason,
    decimal TotalInterest, decimal TotalAmount, IReadOnlyList<CreditPaymentResponse> Payments, DebtSeasonReference? Season = null);

// The payments are those of goods received on ReceivedOn (today) and paid on time.
public sealed record CreditPlanQuote(decimal Amount, DateOnly ReceivedOn, int InterestFreeMonths, decimal MonthlyInterestRate,
    decimal OverdueMonthlyRate, decimal MinInstallmentPrincipal, string TermsKey, bool Eligible, string ReasonCode,
    decimal AvailableCredit, decimal OverdueAmount, IReadOnlyList<CreditPlanOption> Plans, int OverdueCreditBlockDays = 0, int CutoffDay = 20);

// The plan an order was accepted with. Payments: expected while nothing was received; afterwards the debts are the schedule.
public sealed record OrderCreditPlanResponse(string Plan, int Installments, int InterestFreeMonths, decimal MonthlyInterestRate,
    decimal OverdueMonthlyRate, DateTimeOffset AcceptedAt, Guid AcceptedBy, IReadOnlyList<CreditPaymentResponse> Payments);

public sealed record CreditPlanQuoteRequest(decimal Amount);

public sealed class CreditPlanQuoteRequestValidator : AbstractValidator<CreditPlanQuoteRequest>
{
    public CreditPlanQuoteRequestValidator() =>
        RuleFor(r => r.Amount).GreaterThan(0).Must(CreditMoney.Valid).WithMessage("Amount must be a positive whole number of VND.");
}

public sealed class CreditPlanChoiceValidator : AbstractValidator<CreditPlanChoice>
{
    public CreditPlanChoiceValidator()
    {
        RuleFor(c => c.Plan).Must(v => EnumText.TryParse<CreditPlanType>(v, out _))
            .WithMessage("Plan must be END_OF_MONTH, INSTALLMENTS or SEASON_END.");
        RuleFor(c => c.Installments).Must(v => v is { } count && CreditTerms.InstallmentCounts.Contains(count))
            .When(c => IsInstallments(c.Plan))
            .WithMessage($"Installments must be one of {string.Join(", ", CreditTerms.InstallmentCounts)}.");
        RuleFor(c => c.Installments).Must(v => v is null or 1).When(c => !IsInstallments(c.Plan))
            .WithMessage("Only the INSTALLMENTS plan has a number of installments.");
        RuleFor(c => c.TermsAccepted).Equal(true).WithMessage("Khách cần đồng ý điều khoản mua chịu trước khi đặt đơn.");
        RuleFor(c => c.TermsKey).NotEmpty().MaximumLength(50);
    }

    private static bool IsInstallments(string? plan) => EnumText.TryParse<CreditPlanType>(plan, out var type) && type == CreditPlanType.Installments;
}

// What the store offers a customer now: its rates and the free months of the customer's credit tier.
public sealed record CreditOffer(int InterestFreeMonths, decimal MonthlyRate, decimal OverdueMonthlyRate)
{
    public CreditScheduleRules Rules { get; init; } = CreditScheduleRules.Legacy;
    public Guid? TierId { get; init; }
    public string TermsKey => Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            InterestFreeMonths,
            MonthlyRate = MonthlyRate.ToString("0.##", CultureInfo.InvariantCulture),
            OverdueMonthlyRate = OverdueMonthlyRate.ToString("0.##", CultureInfo.InvariantCulture),
            Rules, TierId
        })));

    public CreditTerms Terms(CreditPlanType plan, int installments) => (plan switch
    {
        CreditPlanType.EndOfMonth => CreditTerms.EndOfMonth(InterestFreeMonths, OverdueMonthlyRate),
        CreditPlanType.SeasonEnd => CreditTerms.SeasonEnd(InterestFreeMonths, MonthlyRate, OverdueMonthlyRate),
        _ => CreditTerms.InInstallments(installments, InterestFreeMonths, MonthlyRate, OverdueMonthlyRate),
    }) with { Rules = Rules, TierId = TierId };
}

// The payments of goods received on a day, under the accepted terms. Season is set only when the debt is collected with it.
public sealed record CreditPlanSchedule(CreditTerms Terms, IReadOnlyList<PlannedInstallment> Payments, CropSeason? Season, DebtDue? Due)
{
    public IReadOnlyList<CreditPaymentResponse> Response { get; } =
        Payments.Select(p => new CreditPaymentResponse(p.Number, p.DueDate, p.Principal, p.Interest, p.Total)).ToList();
}

// Shared by the quote, the order, its response and the debt posting, so the customer is shown what will be booked.
public static class CreditPlans
{
    public static async Task<CreditOffer> OfferAsync(IAgriSageDbContext db, Guid storeId, Guid farmerId, DateOnly today, CancellationToken token)
    {
        var policy = await db.StoreDebtPolicies.AsNoTracking().SingleOrDefaultAsync(p => p.StoreId == storeId, token) ?? new StoreDebtPolicy(storeId);
        // The customer's tier gives the free months and may replace the store's rates (2026-12-18).
        var tier = await db.FarmerCreditProfiles.AsNoTracking().Where(p => p.StoreId == storeId && p.FarmerProfileId == farmerId && p.CreditTier != null)
            .Select(p => new { p.CreditTier!.Id, p.CreditTier.AllowedInstallments, p.CreditTier.UseStoreFreeMonths, p.CreditTier.InterestFreeMonths, p.CreditTier.MonthlyInterestRate, p.CreditTier.OverdueMonthlyRate })
            .SingleOrDefaultAsync(token);
        var preference = await db.FarmerCreditProfiles.AsNoTracking()
            .Where(p => p.StoreId == storeId && p.FarmerProfileId == farmerId && p.PreferenceUntil >= today)
            .Select(p => new { p.PreferredMonthlyRate, p.PreferredMonths }).SingleOrDefaultAsync(token);
        var rules = policy.ScheduleRules ?? CreditScheduleRules.Legacy;
        if (tier?.AllowedInstallments is { } allowed)
        {
            var counts = rules.Counts().Intersect(allowed.Split(',').Select(int.Parse)).ToArray();
            if (counts.Length == 0) throw new BusinessRuleException("Kỳ hạn của hạng không còn phù hợp chính sách cửa hàng.");
            rules = rules with { AllowedMonths = string.Join(",", counts) };
        }
        var rate = tier?.MonthlyInterestRate ?? policy.MonthlyInterestRate;
        if (preference?.PreferredMonthlyRate is { } discount) rate = Math.Min(rate, discount);
        if (preference?.PreferredMonths is { } months && rules.Counts().Contains(months))
            rules = rules with { AllowedMonths = months.ToString(CultureInfo.InvariantCulture) };
        return new CreditOffer(tier is null || tier.UseStoreFreeMonths ? policy.DefaultFreeMonths : tier.InterestFreeMonths, rate,
            tier?.OverdueMonthlyRate ?? policy.OverdueMonthlyRate) { Rules = rules, TierId = tier?.Id };
    }

    // seasonId: the season the order belongs to (or would join). A season closed or due before the goods arrive is not used.
    public static async Task<CreditPlanSchedule> ScheduleAsync(IAgriSageDbContext db, Guid storeId, CreditTerms accepted, Guid? seasonId,
        decimal principal, DateOnly receivedOn, CancellationToken token)
    {
        var season = accepted.Plan == CreditPlanType.SeasonEnd && seasonId is { } id
            ? await db.CropSeasons.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && s.StoreId == storeId
                && s.ClosedAt == null && s.PaymentDueDate >= receivedOn, token)
            : null;
        var due = season is null ? null
            : DebtDueCalculator.Calculate(season, receivedOn, 0, await DebtDueLookup.CapAsync(db, storeId, token));
        var terms = accepted.ForReceived(principal, receivedOn, due?.DueDate);
        return new(terms, CreditInterest.Schedule(terms, principal, receivedOn, due?.DueDate), season, due);
    }

    // Checks the customer's choice against the current offer and records it on the new order.
    public static async Task AcceptAsync(IAgriSageDbContext db, Order order, CreditPlanChoice choice, Guid actorId, DateTimeOffset at, CancellationToken token)
    {
        if (order.SettlementType != Domain.Features.Orders.Enums.SettlementType.Credit || order.FarmerProfileId is not { } farmer)
            throw new BusinessRuleException("Only a CREDIT order has a credit plan.");
        if (!EnumText.TryParse<CreditPlanType>(choice.Plan, out var plan)) throw new BusinessRuleException("Unknown credit plan.");
        if (!choice.TermsAccepted) throw Refuse("TERMS_NOT_ACCEPTED", "Khách cần đồng ý điều khoản mua chịu trước khi đặt đơn.");
        var offer = await OfferAsync(db, order.StoreId, farmer, BusinessCalendar.Today(at), token);
        if (choice.TermsKey != offer.TermsKey)
            throw Refuse("TERMS_CHANGED", "Điều khoản mua chịu vừa thay đổi. Vui lòng xem lại lịch trả rồi đồng ý lại.");
        var installments = choice.Installments ?? 1;
        if (plan == CreditPlanType.Installments && !offer.Rules.CountsFor(order.TotalAmount).Contains(installments))
            throw Refuse("AMOUNT_TOO_SMALL",
                $"Đơn {order.TotalAmount:0} đ không chia được {installments} kỳ: mỗi kỳ phải từ {offer.Rules.MinimumPrincipal:0} đ.");
        if (plan == CreditPlanType.SeasonEnd && await DebtDueLookup.OpenSeasonOnAsync(db, order.StoreId, BusinessCalendar.Today(at), token) is null)
            throw Refuse("NO_OPEN_SEASON", "Hiện không có vụ nào đang nhận đơn nên chưa chọn được cách trả cuối vụ.");
        order.AcceptCreditTerms(offer.Terms(plan, installments), actorId, at);
    }

    // The value still to be handed over, less the money already paid, as expected if it is received today.
    public static async Task<OrderCreditPlanResponse?> DescribeAsync(IAgriSageDbContext db, Order order, DateOnly today, CancellationToken token)
    {
        if (order.AcceptedCreditTerms is not { } terms) return null;
        IReadOnlyList<CreditPaymentResponse> payments = [];
        var open = order.Items.Where(i => !i.IsDeleted).ToList();
        if (open.Any(i => i.RemainingBaseQuantity > 0) && open.All(i => i.FulfilledBaseQuantity == 0))
        {
            var value = open.Sum(i => CostRounding.RoundMoney(i.RemainingBaseQuantity * i.UnitPrice / i.ConversionToBaseSnapshot));
            var unpaid = value - await new Payments.OrderPrepaymentLedger(db).GetAvailableAsync(order.Id, token);
            var season = order.CropSeasonId
                ?? (order.ConfirmedAt is null ? (await DebtDueLookup.OpenSeasonOnAsync(db, order.StoreId, today, token))?.Id : null);
            if (unpaid > 0) payments = (await ScheduleAsync(db, order.StoreId, terms, season, unpaid, today, token)).Response;
        }

        return new(EnumText.Format(terms.Plan), terms.Installments, terms.InterestFreeMonths, terms.MonthlyRate, terms.OverdueMonthlyRate,
            order.CreditTermsAcceptedAt!.Value, order.CreditTermsAcceptedBy!.Value, payments);
    }

    private static BusinessRuleException Refuse(string code, string message) =>
        new(message, new Dictionary<string, string[]> { ["creditPlan"] = [code] });
}

public interface ICreditPlanService
{
    Task<CreditPlanQuote> QuoteAsync(Guid farmerId, decimal amount, CancellationToken token);

    Task<CreditPlanQuote> QuoteOwnAsync(decimal amount, CancellationToken token);
}

public sealed class CreditPlanService(IAgriSageDbContext db, ICreditEligibilityService eligibility, Customers.CurrentFarmer currentFarmer,
    IDateTimeProvider clock) : ICreditPlanService
{
    public async Task<CreditPlanQuote> QuoteOwnAsync(decimal amount, CancellationToken token) =>
        await QuoteAsync((await currentFarmer.GetAsync(token)).FarmerProfileId, amount, token);

    public async Task<CreditPlanQuote> QuoteAsync(Guid farmerId, decimal amount, CancellationToken token)
    {
        var store = await ActiveStore.GetIdAsync(db, token);
        var today = BusinessCalendar.Today(clock.UtcNow);
        if (!await db.FarmerProfiles.AsNoTracking().AnyAsync(f => f.Id == farmerId, token)) throw new NotFoundException("Customer", farmerId);
        var check = await eligibility.CheckAsync(farmerId, amount, token);
        var offer = await CreditPlans.OfferAsync(db, store, farmerId, today, token);
        var season = await DebtDueLookup.OpenSeasonOnAsync(db, store, today, token);

        var plans = new List<CreditPlanOption> { await OptionAsync(CreditPlanType.EndOfMonth, 1, null) };
        foreach (var count in offer.Rules.Counts())
            plans.Add(await OptionAsync(CreditPlanType.Installments, count,
                offer.Rules.CountsFor(amount).Contains(count) ? null : "AMOUNT_TOO_SMALL"));
        plans.Add(await OptionAsync(CreditPlanType.SeasonEnd, 1, season is null ? "NO_OPEN_SEASON" : null));

        return new(amount, today, offer.InterestFreeMonths, offer.MonthlyRate, offer.OverdueMonthlyRate, offer.Rules.MinimumPrincipal,
            offer.TermsKey, check.Eligible, check.ReasonCode, check.AvailableCredit, check.OverdueAmount, plans, check.OverdueCreditBlockDays, offer.Rules.CutoffDay);

        async Task<CreditPlanOption> OptionAsync(CreditPlanType plan, int count, string? problem)
        {
            if (problem is not null) return new(EnumText.Format(plan), count, false, problem, 0, 0, []);
            var schedule = await CreditPlans.ScheduleAsync(db, store, offer.Terms(plan, count), season?.Id, amount, today, token);
            var interest = schedule.Payments.Sum(p => p.Interest);
            return new(EnumText.Format(plan), count, true, null, interest, amount + interest, schedule.Response,
                schedule.Season is { } s ? new(s.Id, s.Code, s.Name) : null);
        }
    }
}
