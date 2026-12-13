using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;

namespace AgriSage.Application.Features.Orders;

// Online orders are paid before the store confirms them (FLOW_2 §4-§6), so a Farmer must not be able to order and pay
// for goods the store cannot sell (2026-12-06). The cart shows a stock status per line, checkout refuses a shortage and
// so does a new payOS link for an order not yet confirmed. Nothing is reserved: stock is reserved only at confirmation
// (F1.4), so two Farmers can still race for the last units and the store then cancels one order. Purchase checks use
// the same FEFO and whole/loose packaging allocator as confirmation.
public static class OrderStockCheck
{
    public const string Enough = "ENOUGH";
    public const string NotEnough = "NOT_ENOUGH";
    public const string OutOfStock = "OUT_OF_STOCK";

    // One line of the cart or the order, in base units.
    public sealed record Demand(Guid StoreProductId, long BaseQuantity, long ConversionToBase, string ProductName, string PackagingName,
        Guid? ProductPackagingId = null);

    // Note is null when the line is covered; otherwise the Vietnamese text the Farmer reads under the line.
    public sealed record LineStock(string Status, string? Note, long? AvailableQuantity = null);

    public static async Task<IReadOnlyList<LineStock>> CheckAsync(
        IAgriSageDbContext context, IReadOnlyList<Demand> demands, DateOnly today, CancellationToken cancellationToken)
    {
        var available = await PurchasableStock.LoadAsync(
            context, demands.Select(d => d.StoreProductId).Distinct().ToList(), today, cancellationToken);

        return available.Check(demands);
    }

    // The lines of one store product share its stock: they are short together when their sum exceeds it.
    public static IReadOnlyList<LineStock> Evaluate(IReadOnlyList<Demand> demands, IReadOnlyDictionary<Guid, long> available)
    {
        var totals = demands.GroupBy(d => d.StoreProductId).ToDictionary(g => g.Key, g => (Sum: g.Sum(d => d.BaseQuantity), Lines: g.Count()));

        return demands.Select(d =>
        {
            var stock = available.GetValueOrDefault(d.StoreProductId);
            var (sum, lines) = totals[d.StoreProductId];
            if (stock <= 0)
            {
                return new LineStock(OutOfStock, "Cửa hàng đã hết hàng.");
            }

            if (sum <= stock)
            {
                return new LineStock(Enough, null);
            }

            if (lines > 1)
            {
                return new LineStock(NotEnough, "Các quy cách của sản phẩm này cộng lại nhiều hơn số cửa hàng còn; hãy giảm bớt.");
            }

            var whole = stock / Math.Max(1L, d.ConversionToBase);
            return new LineStock(NotEnough, whole > 0
                ? $"Cửa hàng chỉ còn đủ {whole} {d.PackagingName}."
                : $"Cửa hàng không còn đủ 1 {d.PackagingName}.");
        }).ToList();
    }

    public const string CheckoutAdvice = "Hãy giảm số lượng hoặc bỏ dòng đó rồi đặt lại.";
    public const string PaymentAdvice = "Đơn chưa thể thanh toán; hãy hủy đơn rồi đặt lại, hoặc liên hệ cửa hàng.";

    // 422 with one entry per short line (items[i]); nothing happens when every line is covered.
    public static async Task RequireAsync(
        IAgriSageDbContext context, IReadOnlyList<Demand> demands, DateOnly today, string advice, CancellationToken cancellationToken)
    {
        var stock = await CheckAsync(context, demands, today, cancellationToken);
        var errors = new Dictionary<string, string[]>();
        for (var index = 0; index < demands.Count; index++)
        {
            if (stock[index].Note is { } note)
            {
                errors[$"items[{index}]"] = [$"{demands[index].ProductName} ({demands[index].PackagingName}): {note}"];
            }
        }

        if (errors.Count > 0)
        {
            throw new BusinessRuleException(
                $"Cửa hàng không đủ hàng cho {errors.Count} dòng: {string.Join(" ", errors.Values.Select(v => v[0]))} {advice}",
                errors);
        }
    }
}
