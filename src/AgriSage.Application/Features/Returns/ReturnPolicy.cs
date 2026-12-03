using AgriSage.Application.Common;

namespace AgriSage.Application.Features.Returns;

// The store's return and exchange policy (user, 2026-12-03; FLOW_4 §6): goods are requested back within 30 days of
// receipt — through the 30th Vietnam calendar day after the SALE movement — for Farmers and staff alike, with no
// override. The whole-selling-unit half of the policy lives on SalesReturn (EnsureWholeSellingUnits).
public static class ReturnPolicy
{
    public const int WindowDays = 30;

    public const string WindowClosedReason =
        "Đã quá 30 ngày kể từ ngày nhận hàng nên đơn này không còn đổi hoặc trả được (chính sách đổi trả của cửa hàng).";

    /// <summary>The last Vietnam calendar day on which goods received at <paramref name="receivedAt"/> can be requested back.</summary>
    public static DateOnly Deadline(DateTimeOffset receivedAt) => BusinessCalendar.Today(receivedAt).AddDays(WindowDays);

    public static bool IsOpen(DateTimeOffset receivedAt, DateTimeOffset utcNow) =>
        BusinessCalendar.Today(utcNow) <= Deadline(receivedAt);
}
