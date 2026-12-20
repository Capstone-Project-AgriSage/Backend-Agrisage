using AgriSage.Application.Common;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Domain.Common;
using AgriSage.Domain.Features.Inventory;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

public sealed class ReplenishmentService(InventoryPlanningData data, IAgriSageDbContext context) : IReplenishmentService
{
    public Task<ReplenishmentPage> GetAsync(string view, ReplenishmentRequest request, CancellationToken token)
        => CalculateAsync(view, request, null, token);

    public async Task<ReplenishmentPreview> PreviewAsync(Guid storeProductId, ReplenishmentPreviewRequest request, CancellationToken token)
    {
        var page = await CalculateAsync("forecast", new ReplenishmentRequest { StoreProductId = storeProductId,
            HistoryDays = 90, HorizonDays = 1 }, request, token);
        var item = page.Items.SingleOrDefault() ?? throw new NotFoundException("StoreProduct", storeProductId);
        var rate = ReplenishmentMath.DailyDemand(item.SoldBaseQuantity, item.ObservedDays, item.SaleDays);
        var safety = request.Method == "MIN_MAX" ? 0 : ReplenishmentMath.EffectiveSafetyStock(request.AutoSafetyStock, request.SafetyStockBase, rate, request.LeadTimeDays);
        var threshold = request.Method == "MIN_MAX" ? request.MinStockLevelBase
            : rate.HasValue ? rate.Value * request.LeadTimeDays + safety
            : (decimal?)request.FallbackMinStockLevelBase;
        return new(item, threshold, page.GeneratedAt, page.FromDate, page.ToDate, safety);
    }

    private async Task<ReplenishmentPage> CalculateAsync(string view, ReplenishmentRequest request,
        ReplenishmentPreviewRequest? preview, CancellationToken token)
    {
        // Receipt confirmation transfers quantity from the open plan to on-hand stock atomically.
        // Read both from one database snapshot, even when a receipt commits between the queries.
        await using var read = await context.BeginSnapshotReadAsync(token);
        var snapshot = await data.LoadAsync(request.HistoryDays, request.Search, request.CategoryId, request.StoreProductId, token);
        var today = snapshot.Today;
        var through = today.AddDays(90);
        var rules = await (from r in context.SeasonalRules.AsNoTracking()
                           where r.StoreId == snapshot.StoreId && r.IsActive && r.EndsOn >= today && r.StartsOn <= through
                           join i in context.SeasonalRuleItems on r.Id equals i.SeasonalRuleId
                           orderby r.StartsOn, r.Id
                           select new { i.StoreProductId, r.Id, r.Name, r.CropType, r.Region, r.StartsOn, r.EndsOn,
                               r.PrepareDays, i.TargetStockLevelBase, i.Priority })
                           .ToListAsync(token);
        var lots = snapshot.Lots.ToLookup(l => l.ProductId);
        var sales = snapshot.Sales.ToLookup(s => s.ProductId);
        var observed = snapshot.Observations.ToDictionary(o => o.ProductId, o => BusinessCalendar.Today(o.FirstAt));
        var seasonal = rules.ToLookup(r => r.StoreProductId);
        var productIds = snapshot.Products.Select(product => product.Id).ToArray();
        var openReceipts = await (from plan in context.PurchasePlans.AsNoTracking()
                                  join line in context.PurchasePlanLines on plan.Id equals line.PurchasePlanId
                                  where plan.StoreId == snapshot.StoreId &&
                                      (plan.Status == "COMMITTED" || plan.Status == "ORDERED" || plan.Status == "PARTIALLY_RECEIVED") &&
                                      productIds.Contains(line.StoreProductId) &&
                                      line.ReceivedBaseQuantity < line.OrderedBaseQuantity
                                  select new { line.StoreProductId, plan.ExpectedOn,
                                      Quantity = line.OrderedBaseQuantity - line.ReceivedBaseQuantity }).ToListAsync(token);
        var quantityMetadata = await InventoryQuantityReadModel.LoadAsync(context, productIds, today, token);
        await read.CommitAsync(token);
        var incomingByProduct = openReceipts.ToLookup(line => line.StoreProductId);
        var rows = new List<ReplenishmentItem>();
        foreach (var saved in snapshot.Products.Where(p => p.Enabled || preview is not null))
        {
            var p = preview is null ? saved : saved with { Method = preview.Method, Lead = preview.LeadTimeDays,
                Minimum = preview.Method == "MIN_MAX" ? preview.MinStockLevelBase : saved.Minimum,
                Target = preview.Method == "MIN_MAX" ? preview.TargetStockLevelBase : saved.Target,
                Safety = preview.SafetyStockBase, Coverage = preview.TargetCoverageDays,
                FallbackMinimum = preview.FallbackMinStockLevelBase, AutoSafetyStock = preview.AutoSafetyStock };
            var productLots = lots[p.Id].ToArray();
            var onHand = productLots.Sum(l => l.OnHand);
            var reserved = productLots.Sum(l => l.Reserved);
            var sellable = productLots.Where(l => l.SaleAllowed && l.Status == "ACTIVE" && (l.Expiry is null || l.Expiry >= today))
                .Sum(l => l.OnHand - l.Reserved);
            var incoming = incomingByProduct[p.Id];
            var pending = incoming.Sum(line => line.Quantity);
            var inTime = incoming.Where(line => line.ExpectedOn >= today && line.ExpectedOn <= today.AddDays(p.Lead))
                .Sum(line => line.Quantity);
            var stockPosition = pending > long.MaxValue - sellable ? long.MaxValue : sellable + pending;
            var averageBaseCost = onHand > 0 ? productLots.Sum(l => l.Value) / onHand : (decimal?)null;
            var estimatedPurchaseUnitCost = averageBaseCost is { } cost && p.PackagingId.HasValue && p.Multiple > 0 &&
                cost <= CostRounding.MaxMoney / p.Multiple
                    && CostRounding.RoundPurchasePrice(cost * p.Multiple) <= CostRounding.MaxMoney
                    ? CostRounding.RoundPurchasePrice(cost * p.Multiple) : (decimal?)null;
            var sold = Math.Max(0, sales[p.Id].Sum(s => s.NetQuantity));
            var days = observed.TryGetValue(p.Id, out var first) ? Math.Clamp(today.DayNumber - first.DayNumber, 0, request.HistoryDays) : 0;
            var saleDays = sales[p.Id].Count(s => s.SaleQuantity > 0);
            var rate = ReplenishmentMath.DailyDemand(sold, days, saleDays);
            p = p with { Safety = ReplenishmentMath.EffectiveSafetyStock(p.Method == "DEMAND_BASED" && p.AutoSafetyStock, p.Safety, rate, p.Lead) };
            var status = rate is null ? "INSUFFICIENT_HISTORY" : rate == 0 ? "NO_DEMAND" : "SUFFICIENT";
            var applicable = seasonal[p.Id].Where(r => r.StartsOn.DayNumber - today.DayNumber <= r.PrepareDays).ToArray();
            var seasonalTarget = applicable.Select(r => r.TargetStockLevelBase).Max();
            var demandBased = p.Method == "DEMAND_BASED";
            var effectiveMinimum = demandBased ? (rate is null ? p.FallbackMinimum : null) : p.Minimum;
            var target = demandBased
                ? ReplenishmentMath.Target(null, effectiveMinimum, rate, p.Lead, p.Coverage, p.Safety, seasonalTarget)
                : ReplenishmentMath.Target(p.Target, p.Minimum, null, p.Lead, p.Coverage, 0, seasonalTarget);
            var belowMinimum = effectiveMinimum.HasValue && sellable < effectiveMinimum;
            var leadRisk = demandBased && rate.HasValue && sellable <= rate.Value * p.Lead + p.Safety;
            var seasonalShortage = applicable.Length > 0 && target > sellable;
            var shouldOrder = sellable == 0 || belowMinimum || leadRisk || seasonalShortage;
            var quantity = shouldOrder ? ReplenishmentMath.PurchaseQuantity(target, stockPosition, p.Multiple)
                : target.HasValue ? 0L : (long?)null;
            var daysOfStock = sellable == 0 ? 0m : ReplenishmentMath.DaysRemaining(sellable, rate);
            // Dates are estimates under the current sales rate, not promises of a supplier arrival.
            DateOnly? stockout = sellable == 0 ? today : daysOfStock is { } d && d <= 3650
                ? today.AddDays((int)decimal.Floor(d)) : null;
            DateOnly? orderDate = stockout?.AddDays(-p.Lead);
            var reasons = new List<string>();
            if (sellable <= 0) reasons.Add("OUT_OF_STOCK");
            if (belowMinimum) reasons.Add("LOW_STOCK");
            if (leadRisk) reasons.Add("LEAD_TIME_RISK");
            if (seasonalShortage) reasons.Add("SEASONAL");
            if (target is null || p.PackagingId is null) reasons.Add("NEEDS_CONFIGURATION");
            if (view == "suggestions" && !reasons.Any(r => r != "NEEDS_CONFIGURATION")) continue;
            if (view == "seasonal" && applicable.Length == 0) continue;
            var priority = sellable == 0 || (daysOfStock.HasValue && daysOfStock <= p.Lead)
                ? "HIGH" : reasons.Any(r => r is "LOW_STOCK" or "LEAD_TIME_RISK" or "SEASONAL") ? "MEDIUM" : "LOW";
            if (seasonalShortage && (view is "suggestions" or "seasonal"))
                priority = EnumText.Format(applicable.Max(r => r.Priority));
            var warnings = new List<string> { "Dự báo từ lượng bán thực tế; chưa khôi phục nhu cầu bị mất trong những ngày hết hàng." };
            if (rate is null) warnings.Add("Cần ít nhất 14 ngày theo dõi và 3 ngày có xuất bán để dự báo.");
            if (demandBased && rate is null && effectiveMinimum.HasValue)
                warnings.Add($"Đang dùng mức tồn tối thiểu dự phòng: {effectiveMinimum} {p.Unit}.");
            if (p.PackagingId is null) warnings.Add("Chưa cấu hình quy cách mua đang hoạt động; không thể quy đổi lượng đặt nhập.");
            if (shouldOrder && target.HasValue && quantity is null)
                warnings.Add("Số lượng sau khi làm tròn theo quy cách mua vượt giới hạn.");
            if (p.PreferredSupplierId.HasValue && p.PreferredSupplierName is null)
                warnings.Add("Nhà cung cấp ưu tiên đã ngừng hoạt động. Kiểm tra lại cấu hình nhập hàng.");
            if (productLots.Any(l => l.Expiry != null && l.OnHand > 0))
                warnings.Add("Ngày hết hàng ước tính theo tốc độ bán hiện tại, chưa trừ tổn thất hết hạn hoặc thay đổi nhu cầu sắp tới. Xem báo cáo rủi ro hạn dùng.");
            if (pending > inTime)
                warnings.Add("Một phần hàng chờ nhập có thể về muộn. Kiểm tra tiến độ trước khi đặt thêm.");
            var forecast = rate is { } dailyRate ? Enumerable.Range(0, request.HorizonDays)
                .Select(offset => new ForecastPoint(today.AddDays(offset), Math.Round(dailyRate, 3))).ToArray() : [];
            var explanation = target is null ? "Chưa đủ dữ liệu hoặc mức tồn mục tiêu để đề xuất số lượng nhập."
                : $"Còn {sellable} {p.Unit} có thể bán; mục tiêu {target} {p.Unit}; chờ nhập {p.Lead} ngày."
                    + (pending > 0 ? $" Đã trừ {pending} {p.Unit} còn chờ nhập, trong đó {inTime} {p.Unit} dự kiến về kịp." : "")
                    + (applicable.Length > 0 ? " Đã xét quy tắc mùa vụ theo mức cao nhất, không cộng trùng." : "");
            rows.Add(new(p.Id, p.Sku, p.Name, p.Unit, onHand, reserved, sellable, effectiveMinimum, target,
                quantity, p.PackagingId is null || quantity is null ? null : quantity / Math.Max(1, p.Multiple),
                p.PackagingId, p.PurchaseUnit, p.Multiple, rate is { } value ? Math.Round(value, 4) : null,
                rate.HasValue ? forecast.Sum(f => f.ExpectedBaseQuantity) : null, daysOfStock, stockout,
                orderDate, p.Lead, sold, days, saleDays, priority, status, reasons, explanation, warnings,
                applicable.Select(r => new SeasonalInfluence(r.Id, r.Name, r.CropType, r.Region, r.StartsOn, r.EndsOn,
                    r.PrepareDays, r.TargetStockLevelBase, EnumText.Format(r.Priority))).ToArray(), forecast,
                p.Method, p.PreferredSupplierName, p.PreferredSupplierName is null ? null : p.PreferredSupplierId,
                pending, inTime, incoming.Select(line => (DateOnly?)line.ExpectedOn).Min(), estimatedPurchaseUnitCost,
                quantityMetadata.GetValueOrDefault(p.Id)?.DisplayPackaging, quantityMetadata.GetValueOrDefault(p.Id)?.Packaging));
        }
        IEnumerable<ReplenishmentItem> filtered = rows;
        if (!string.IsNullOrWhiteSpace(request.Priority)) filtered = filtered.Where(r => r.Priority == request.Priority.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(request.Reason)) filtered = filtered.Where(r => r.ReasonCodes.Contains(request.Reason.Trim().ToUpperInvariant()));
        if (!string.IsNullOrWhiteSpace(request.DataStatus)) filtered = filtered.Where(r => r.DataStatus == request.DataStatus.Trim().ToUpperInvariant());
        rows = filtered.ToList();
        var summary = new ReplenishmentSummary(rows.Count, rows.LongCount(r => r.SellableBaseQuantity == 0),
            rows.LongCount(r => r.Priority == "HIGH"), rows.LongCount(r => r.ReasonCodes.Contains("NEEDS_CONFIGURATION")),
            rows.LongCount(r => r.DataStatus == "INSUFFICIENT_HISTORY"), rows.LongCount(r => r.Seasons.Count > 0));
        Func<ReplenishmentItem, IComparable> key = request.SortBy.Trim().ToLowerInvariant() switch {
            "name" => r => r.ProductName,
            "stockout" => r => r.DaysOfStock ?? decimal.MaxValue,
            "quantity" => r => r.SuggestedBaseQuantity ?? -1L,
            _ => r => r.Priority == "HIGH" ? 0 : r.Priority == "MEDIUM" ? 1 : 2
        };
        var prioritizeSeasonal = view == "suggestions" && request.SortBy.Trim().Equals("priority", StringComparison.OrdinalIgnoreCase);
        var ordered = rows.OrderBy(r => prioritizeSeasonal && !r.ReasonCodes.Contains("SEASONAL"));
        ordered = request.Descending ? ordered.ThenByDescending(key) : ordered.ThenBy(key);
        return new(ordered.ThenBy(r => r.Sku).ThenBy(r => r.StoreProductId).Skip(request.Skip).Take(request.PageSize).ToArray(),
            request.Page, request.PageSize, rows.Count, summary, snapshot.GeneratedAt,
            today.AddDays(-request.HistoryDays), today.AddDays(-1), request.HorizonDays);
    }
}
