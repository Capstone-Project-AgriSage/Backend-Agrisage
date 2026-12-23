using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Debt;

namespace AgriSage.Domain.Features.Credit.Entities;

// Default credit policy; the individual Farmer Credit Profile remains authoritative.
public sealed class CreditTier : SoftDeletableEntity
{
    private CreditTier()
    {
    }

    public CreditTier(
        Guid storeId,
        string code,
        string name,
        decimal defaultCreditLimit,
        int defaultPaymentTermDays,
        string? description = null,
        int interestFreeMonths = CreditTerms.DefaultInterestFreeMonths)
    {
        StoreId = storeId;
        Code = Guard.NotNullOrWhiteSpace(code);
        Update(name, description, defaultCreditLimit, defaultPaymentTermDays, interestFreeMonths);
        IsActive = true;
    }

    public Guid StoreId { get; private set; }

    // Tier code values are examples only in the database design (STANDARD, SILVER, ...).
    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public string? Description { get; private set; }

    public decimal DefaultCreditLimit { get; private set; }

    public int DefaultPaymentTermDays { get; private set; }

    // First months of an instalment or season-end purchase without interest (Thường 1, Thân thiết 2, VIP 3).
    public string? AllowedInstallments { get; private set; }
    public int? StaffExtensionLimit { get; private set; }
    public bool UseStoreFreeMonths { get; private set; }

    public void SetRestrictions(int[]? months, int? extensions, bool useStoreFreeMonths)
    {
        if (extensions < 0 || months is { Length: 0 } || (months != null &&
            (months.Distinct().Count() != months.Length || months.Any(n => !CreditTerms.InstallmentCounts.Contains(n)))))
            throw new DomainException("Invalid tier restrictions.");
        AllowedInstallments = months is null ? null : string.Join(",", months.Order());
        StaffExtensionLimit = extensions;
        UseStoreFreeMonths = useStoreFreeMonths;
    }

    public int InterestFreeMonths { get; private set; }

    // The tier's own rates in percent a month (2026-12-18); null uses the store's. 0 means no interest of that kind, so the
    // owner can sell to a tier without interest. Copied onto each purchase when its terms are accepted.
    public decimal? MonthlyInterestRate { get; private set; }

    public decimal? OverdueMonthlyRate { get; private set; }

    public bool IsActive { get; private set; }

    public void SetInterestRates(decimal? monthlyInterestRate, decimal? overdueMonthlyRate)
    {
        if (monthlyInterestRate is { } m && !CreditTerms.IsRate(m) || overdueMonthlyRate is { } o && !CreditTerms.IsRate(o))
            throw new DomainException($"Interest rates must be between 0 and {CreditTerms.MaxMonthlyRate} percent a month.");
        MonthlyInterestRate = monthlyInterestRate;
        OverdueMonthlyRate = overdueMonthlyRate;
    }

    public void Update(string name, string? description, decimal defaultCreditLimit, int defaultPaymentTermDays,
        int interestFreeMonths)
    {
        if (!CreditTerms.IsInterestFreeMonths(interestFreeMonths))
            throw new DomainException($"Interest-free months must be between {CreditTerms.MinInterestFreeMonths} and {CreditTerms.MaxInterestFreeMonths}.");
        Name = Guard.NotNullOrWhiteSpace(name);
        Description = description;
        DefaultCreditLimit = Guard.NonNegativeMoney(defaultCreditLimit);
        DefaultPaymentTermDays = (int)Guard.NotNegative(defaultPaymentTermDays);
        InterestFreeMonths = interestFreeMonths;
    }

    public void Activate() => IsActive = true;

    public void Deactivate() => IsActive = false;
}
