using AgriSage.Domain.Common.Exceptions;

namespace AgriSage.Domain.Features.Debt;

// Canonical order gives stable equality in the policy audit and the accepted terms.
public sealed record CreditScheduleRules(int CutoffDay, long MinimumPrincipal, string AllowedMonths, InstallmentLimits? Limits = null)
{
    public static CreditScheduleRules Legacy { get; } = new(CreditInterest.NextMonthFromDay - 1,
        (long)CreditTerms.MinInstallmentPrincipal, string.Join(",", CreditTerms.InstallmentCounts));

    public static CreditScheduleRules Create(int day, long minimum, IReadOnlyList<int> months)
    {
        if (day is < 1 or > 31 || minimum is < 1 or > 999_999_999_999 ||
            months.Count == 0 || months.Distinct().Count() != months.Count || months.Any(n => !CreditTerms.InstallmentCounts.Contains(n)))
            throw new DomainException("Invalid cutoff day, minimum principal or installment terms.");
        return new(day, minimum, string.Join(",", months.Order()));
    }

    public CreditScheduleRules WithLimits(InstallmentLimits? limits)
    {
        if (limits is null) return this;
        if (!limits.ValidFor(Counts())) throw new DomainException("Invalid installment extension limits.");
        return this with { Limits = limits == new InstallmentLimits() ? null : limits };
    }

    public int[] Counts() => AllowedMonths.Split(',').Select(int.Parse).ToArray();
    public IEnumerable<int> CountsFor(decimal principal) => Counts().Where(n => principal >= n * MinimumPrincipal);
}

/// Optional limits accepted on the order. Null keeps the original policy for legacy orders.
public sealed record InstallmentLimits(int? MaxMoves = null, int? MaxAddedMonths = null, int? MaxTotalMonths = null)
{
    public bool ValidFor(IEnumerable<int> counts) =>
        MaxMoves is not < 0 && MaxAddedMonths is not < 0 && MaxTotalMonths is not < 1 &&
        (MaxTotalMonths is not { } total || counts.All(n => n <= total));

    // Count forward moves only. Moving back later must not restore a previously used extension.
    public bool Allows(int moves, int addedMonths, int originalMonths, int requestedMonths) =>
        (MaxMoves is not { } max || moves < max) &&
        (MaxAddedMonths is not { } extension || (long)addedMonths + requestedMonths <= extension) &&
        (MaxTotalMonths is not { } total || (long)originalMonths + addedMonths + requestedMonths <= total);
}
