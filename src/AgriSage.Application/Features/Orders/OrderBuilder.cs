using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Auth;
using AgriSage.Application.Features.Pricing;
using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Inventory;
using AgriSage.Domain.Features.Customers.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Orders;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Products.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Orders;

public sealed record OrderDraft(
    OrderSource Source,
    CustomerType CustomerType,
    SettlementType SettlementType,
    FulfillmentType FulfillmentType,
    IReadOnlyList<OrderItemRequest> Lines,
    Guid? FarmerProfileId = null,
    string? CustomerName = null,
    string? CustomerPhone = null,
    Guid? AddressId = null,
    DeliveryAddressRequest? DeliveryAddress = null,
    string? Note = null,
    // Staff only: lets a line carry a price different from the suggested one (decision D4). Online checkout passes false.
    bool AllowPriceOverride = false,
    // Online checkout: the Farmer pays before the store confirms, so a line the sellable stock cannot cover is refused
    // (OrderStockCheck, 2026-12-06). Counter and staff orders find out at confirmation, as before.
    bool RequireStock = false,
    // A CREDIT order part of which is already paid (an exchange's replacement paid partly by exchange credit): the
    // caller checks the credit it needs; confirmation re-checks it under the customer lock (OrderSettlementGuard).
    bool CreditCheckedByCaller = false,
    // The customer's choice of how to pay a CREDIT order; the actor is who accepted the terms (or read them to the customer).
    CreditPlanChoice? CreditPlan = null,
    // Store owner only: why this CREDIT order may go through although the customer has debt overdue past the store's limit.
    string? OverdueCreditReason = null);

// A line checked against the catalog and the order's price list, ready for Order.AddItem.
public sealed record ResolvedOrderLine(
    StoreProduct StoreProduct,
    ProductPackaging Packaging,
    string Sku,
    string ProductName,
    string PackagingName,
    long Quantity,
    decimal SuggestedUnitPrice,
    PriceOverride? PriceOverride);

// Shared step (api-flows README §3.2 / §4.9; task F1.2): builds a PENDING_CONFIRMATION order with its number and the
// customer, price list, address and line snapshots. It reads only; it never saves and does not add the order to the
// context, so the caller (counter order, online checkout, quick sale) decides what is saved together.
public sealed class OrderBuilder(
    IAgriSageDbContext context,
    IPriceResolver prices,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    AuditTrail audit,
    ICreditEligibilityService creditEligibility)
{
    public const string WalkInDefaultName = "Khách lẻ";

    public async Task<Order> BuildAsync(OrderDraft draft, CancellationToken cancellationToken)
    {
        var actor = currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var now = clock.UtcNow;

        var (farmer, name, phone) = await ResolveCustomerAsync(draft, cancellationToken);
        var priceContext = await prices.GetContextAsync(farmer?.Id, now, cancellationToken);
        var lines = await ResolveLinesAsync(
            storeId, priceContext.PriceListId, draft.Lines, draft.AllowPriceOverride, cancellationToken);

        DeliveryAddress? address = null;
        Guid? sourceAddressId = null;
        if (draft.FulfillmentType == FulfillmentType.Delivery)
        {
            (address, sourceAddressId) = await ResolveDeliveryAddressAsync(
                farmer?.UserId, draft.AddressId, draft.DeliveryAddress, cancellationToken);
        }
        else if (draft.AddressId is not null || draft.DeliveryAddress is not null)
        {
            throw new BusinessRuleException("A PICKUP order has no delivery address.");
        }

        var number = await DocumentNumbers.NextAsync(
            context.Orders.IgnoreQueryFilters().AsNoTracking().Where(o => o.StoreId == storeId).Select(o => o.OrderNumber),
            DocumentNumbers.Order,
            BusinessCalendar.Today(now),
            cancellationToken);

        var order = new Order(
            storeId, number, draft.Source, draft.CustomerType, actor, name, draft.SettlementType, draft.FulfillmentType,
            farmer?.Id, phone, priceContext.CustomerGroupId, priceContext.PriceListId, address, sourceAddressId,
            Texts.Clean(draft.Note));

        foreach (var line in lines)
        {
            AddLine(order, line);
        }

        if (draft.RequireStock)
        {
            await OrderStockCheck.RequireAsync(context, StockDemands(order), BusinessCalendar.Today(now), OrderStockCheck.CheckoutAdvice, cancellationToken);
        }

        if (draft.CreditPlan is { } choice)
        {
            await CreditPlans.AcceptAsync(context, order, choice, actor, now, cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(draft.OverdueCreditReason))
        {
            if (!RoleCodeFormat.TryParse(currentUser.Role, out var role) || role is not (RoleCode.StoreOwner or RoleCode.Admin))
                throw new ForbiddenException("Only the store owner can allow credit despite overdue debt.");
            order.AllowOverdueCredit(actor, now, draft.OverdueCreditReason);
        }

        if (draft.SettlementType == SettlementType.Credit)
        {
            if (!draft.CreditCheckedByCaller)
                CreditEligibilityService.RequireEligible(await creditEligibility.CheckAsync(
                    farmer!.Id, order.TotalAmount, cancellationToken, order.OverdueCreditAllowed));
            var today = BusinessCalendar.Today(now);
            foreach (var demand in order.Items.GroupBy(i => i.StoreProductId))
            {
                var available = (await SellableStock.AvailableBaseAsync(context, [demand.Key], today, cancellationToken))
                    .GetValueOrDefault(demand.Key);
                if (demand.Sum(i => i.BaseQuantity) > available)
                    throw new BusinessRuleException("Not enough sellable stock for the credit order.");
            }
        }

        return order;
    }

    // What each line of the order still needs from stock, in base units.
    public static IReadOnlyList<OrderStockCheck.Demand> StockDemands(Order order) =>
        order.Items.Select(i => new OrderStockCheck.Demand(
            i.StoreProductId, i.RemainingBaseQuantity, i.ConversionToBaseSnapshot, i.ProductNameSnapshot, i.PackagingNameSnapshot,
            i.ProductPackagingId)).ToList();

    // Adds the resolved line to the order and returns the new item.
    public static OrderItem AddLine(Order order, ResolvedOrderLine line) =>
        order.AddItem(
            line.StoreProduct, line.Packaging, line.Sku, line.ProductName, line.PackagingName, line.Quantity,
            line.SuggestedUnitPrice, line.PriceOverride);

    // Sellable ACTIVE store products and ACTIVE sale packagings, priced by the given list. Every problem is reported
    // per line (items[i]) in one 422. Used for new orders and for lines added to an existing order, which keep the
    // order's own price list instead of resolving it again.
    public async Task<IReadOnlyList<ResolvedOrderLine>> ResolveLinesAsync(
        Guid storeId,
        Guid priceListId,
        IReadOnlyList<OrderItemRequest> lines,
        bool allowPriceOverride,
        CancellationToken cancellationToken)
    {
        var actor = currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.");
        var storeProductIds = lines.Select(l => l.StoreProductId).Distinct().ToList();
        var packagingIds = lines.Select(l => l.ProductPackagingId).Distinct().ToList();

        var storeProducts = await context.StoreProducts.AsNoTracking().Include(sp => sp.Product)
            .Where(sp => sp.StoreId == storeId && storeProductIds.Contains(sp.Id))
            .ToDictionaryAsync(sp => sp.Id, cancellationToken);
        var packagings = await context.ProductPackagings.AsNoTracking().Include(p => p.Unit)
            .Where(p => packagingIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);
        var suggested = await prices.GetPricesAsync(
            priceListId,
            lines.Select(l => new PriceLine(l.StoreProductId, l.ProductPackagingId)).Distinct().ToList(),
            cancellationToken);

        var errors = new Dictionary<string, string[]>();
        var maximumDiscount = currentUser.Role == "SALES_STAFF"
            ? await context.Stores.AsNoTracking().Where(s => s.Id == storeId).Select(s => s.StaffMaxDiscountPercent).SingleAsync(cancellationToken)
            : 100m;
        var resolved = new List<ResolvedOrderLine>(lines.Count);
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var problem = Check(line, storeProducts, packagings, suggested, out var storeProduct, out var packaging, out var price);

            PriceOverride? priceOverride = null;
            if (problem is null && line.Discount is { } discount)
            {
                if (!allowPriceOverride) problem = "Khách hàng không được tự áp dụng giảm giá.";
                else if (line.UnitPrice.HasValue || !string.IsNullOrWhiteSpace(line.OverrideReason)) problem = "Không được gửi đồng thời giảm giá và giá bán trực tiếp.";
                else
                {
                    try { priceOverride = new PriceOverride(OrderDiscounts.Apply(price, discount, maximumDiscount), actor, discount.Reason.Trim()); }
                    catch (BusinessRuleException e) { problem = e.Message; }
                }
            }
            if (problem is null && allowPriceOverride && line.UnitPrice is { } unitPrice && unitPrice != price)
            {
                var reason = Texts.Clean(line.OverrideReason);
                if (currentUser.Role == "SALES_STAFF")
                {
                    problem = "Nhân viên không được sửa trực tiếp giá bán. Hãy sử dụng giảm giá trong giới hạn cho phép.";
                }
                else if (reason is null)
                {
                    problem = "A price different from the suggested price needs a reason.";
                }
                else
                {
                    priceOverride = new PriceOverride(unitPrice, actor, reason);
                }
            }

            if (problem is not null)
            {
                errors[$"items[{index}]"] = [problem];
                continue;
            }

            resolved.Add(new ResolvedOrderLine(
                storeProduct!, packaging!, storeProduct!.Product.Sku, storeProduct.Product.Name,
                packaging!.PackagingName ?? packaging.Unit.Name, line.Quantity, price, priceOverride));
        }

        if (errors.Count > 0)
        {
            throw new BusinessRuleException($"{errors.Count} line(s) cannot be ordered; nothing was saved.", errors);
        }

        return resolved;
    }

    // The saved-address snapshot (addressId: one of the customer's own addresses) or the typed one; exactly one.
    public Task<(DeliveryAddress Address, Guid? SourceAddressId)> ResolveDeliveryAddressAsync(
        Guid? customerUserId, Guid? addressId, DeliveryAddressRequest? typed, CancellationToken cancellationToken) =>
        DeliveryAddressResolver.ResolveDeliveryAddressAsync(context, customerUserId, addressId, typed, cancellationToken);

    // One PRICE_OVERRIDE audit row for an item that carries an override, in the caller's unit of work.
    public void RecordPriceOverride(Order order, OrderItem item) =>
        audit.Record(
            "PRICE_OVERRIDE",
            "ORDER",
            order.Id,
            order.StoreId,
            new { item.SuggestedUnitPrice },
            new { orderItemId = item.Id, sku = item.ProductSkuSnapshot, item.UnitPrice },
            item.OverrideReason);

    public void RecordPriceOverrides(Order order)
    {
        foreach (var item in order.Items.Where(i => i.PriceOverridden))
        {
            RecordPriceOverride(order, item);
        }
    }

    private async Task<(FarmerProfile? Farmer, string Name, string? Phone)> ResolveCustomerAsync(
        OrderDraft draft, CancellationToken cancellationToken)
    {
        if (draft.CustomerType == CustomerType.Registered)
        {
            var id = draft.FarmerProfileId ?? throw new BusinessRuleException("A REGISTERED order needs a farmerProfileId.");
            var farmer = await context.FarmerProfiles.AsNoTracking().Include(f => f.User)
                .FirstOrDefaultAsync(f => f.Id == id, cancellationToken)
                ?? throw new NotFoundException("Farmer profile", id);

            // Name and phone always come from the Farmer; client values are ignored.
            return (farmer, farmer.User.FullName, farmer.User.PhoneNumber);
        }

        if (draft.FarmerProfileId is not null)
        {
            throw new BusinessRuleException("A WALK_IN order cannot reference a farmer.");
        }

        if (draft.SettlementType == SettlementType.Credit)
        {
            throw new BusinessRuleException("A walk-in customer cannot buy on credit.");
        }

        // A walk-in buyer takes the goods at the counter; home delivery is for registered customers (2026-12-10).
        if (draft.FulfillmentType == FulfillmentType.Delivery)
        {
            throw new BusinessRuleException("A walk-in customer cannot order home delivery; the goods are picked up at the store.");
        }

        string? phone = null;
        if (Texts.Clean(draft.CustomerPhone) is { } typedPhone)
        {
            phone = ContactNormalizer.TryNormalizePhone(typedPhone, out var normalized)
                ? normalized
                : throw new BusinessRuleException("The customer phone must be a valid Vietnamese mobile number.");
        }

        return (null, Texts.Clean(draft.CustomerName) ?? WalkInDefaultName, phone);
    }

    // Whether a store product and packaging can be ordered now. Used when the order is built and again when it is
    // confirmed (a product can be switched off in between).
    public static string? GetSellabilityProblem(StoreProduct storeProduct, ProductPackaging? packaging)
    {
        if (!storeProduct.IsSellable || !storeProduct.IsActive || storeProduct.Product.Status != ProductStatus.Active)
        {
            return "The product is not for sale.";
        }

        if (packaging is null || packaging.ProductId != storeProduct.ProductId)
        {
            return "The packaging does not belong to this product.";
        }

        return packaging.Status != PackagingStatus.Active || !packaging.IsSaleUnit
            ? "Only ACTIVE sale packagings can be ordered."
            : null;
    }

    private static string? Check(
        OrderItemRequest line,
        Dictionary<Guid, StoreProduct> storeProducts,
        Dictionary<Guid, ProductPackaging> packagings,
        IReadOnlyDictionary<PriceLine, decimal> suggested,
        out StoreProduct? storeProduct,
        out ProductPackaging? packaging,
        out decimal price)
    {
        packaging = null;
        price = 0m;

        if (!storeProducts.TryGetValue(line.StoreProductId, out storeProduct))
        {
            return "The store product does not exist in this store.";
        }

        packagings.TryGetValue(line.ProductPackagingId, out packaging);
        if (GetSellabilityProblem(storeProduct, packaging) is { } problem)
        {
            return problem;
        }

        return suggested.TryGetValue(new PriceLine(line.StoreProductId, line.ProductPackagingId), out price)
            ? null
            : "The price list has no price for this packaging.";
    }
}
