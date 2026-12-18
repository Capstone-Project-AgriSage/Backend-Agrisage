namespace AgriSage.Application.Features.Inventory;

public static class StockPickingPolicy
{
    // Matches the inventory expiry alert's default warning window, inclusive of today.
    public const int ExpiryWarningDays = 30;

    public static bool IsUrgent(DateOnly? expiry, DateOnly today) =>
        expiry.HasValue && expiry.Value >= today && expiry.Value <= today.AddDays(ExpiryWarningDays);
}
