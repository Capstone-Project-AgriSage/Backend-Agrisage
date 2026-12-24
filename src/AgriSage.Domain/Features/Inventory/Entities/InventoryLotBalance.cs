using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Inventory.Enums;

namespace AgriSage.Domain.Features.Inventory.Entities;

// Quantity (base units) and carrying cost of one logical Lot. Changed only through InventoryLot.
// Invariants: on_hand >= 0, 0 <= reserved <= on_hand, total_cost_value >= 0, on_hand = 0 → total = 0.
public sealed class InventoryLotBalance : SoftDeletableChildEntity, IHasConcurrencyVersion
{
    private InventoryLotBalance()
    {
    }

    internal InventoryLotBalance(Guid inventoryLotId)
    {
        InventoryLotId = inventoryLotId;
    }

    public Guid InventoryLotId { get; private set; }

    public long QuantityOnHand { get; private set; }

    public long QuantityReserved { get; private set; }

    public decimal TotalCostValue { get; private set; }

    public long Version { get; private set; }

    public Guid? StockPackagingId { get; private set; }
    public long? StockPackagingConversion { get; private set; }
    public long? WholePackageCount { get; private set; }
    public long? LooseBaseQuantity { get; private set; }
    public long WholeReservedBaseQuantity { get; private set; }
    public bool PackagingConfirmed => WholePackageCount.HasValue && LooseBaseQuantity.HasValue;
    public long AvailableWholeBaseQuantity => PackagingConfirmed
        ? checked(WholePackageCount!.Value * StockPackagingConversion!.Value - WholeReservedBaseQuantity) : 0;
    public long AvailableLooseBaseQuantity => PackagingConfirmed
        ? LooseBaseQuantity!.Value - (QuantityReserved - WholeReservedBaseQuantity) : 0;

    internal void ConfirmPackaging(Guid packagingId, long conversion, long whole, long loose)
    {
        if (packagingId == Guid.Empty || conversion <= 1 || whole < 0 || loose < 0 || QuantityReserved != 0
            || (decimal)whole * conversion + loose != QuantityOnHand)
            throw new DomainException("Đối chiếu bao nguyên và hàng lẻ phải khớp tổng tồn và không còn giữ chỗ.");
        StockPackagingId = packagingId; StockPackagingConversion = conversion;
        WholePackageCount = whole; LooseBaseQuantity = loose;
    }

    internal void OpenPackages(long count)
    {
        Guard.Positive(count);
        if (!PackagingConfirmed || count > AvailableWholeBaseQuantity / StockPackagingConversion!.Value)
            throw new DomainException("Không đủ bao nguyên chưa giữ chỗ để mở. Hãy xác nhận đóng gói trước.");
        var baseQuantity = checked(count * StockPackagingConversion.Value);
        WholePackageCount -= count;
        LooseBaseQuantity = checked(LooseBaseQuantity!.Value + baseQuantity);
    }

    // Loose sales open whole packages of this lot on their own when the loose stock is short (owner decision
    // 2026-12-11: no staff confirmation). Opens the fewest packages that cover the shortfall; on-hand and value stay.
    internal long PackagesToOpenFor(long looseQuantity)
    {
        if (!PackagingConfirmed || looseQuantity <= AvailableLooseBaseQuantity) return 0;
        var conversion = StockPackagingConversion!.Value;
        var count = (looseQuantity - AvailableLooseBaseQuantity + conversion - 1) / conversion;
        return count <= AvailableWholeBaseQuantity / conversion ? count : 0;
    }

    private void OpenPackagesFor(long looseQuantity)
    {
        var count = PackagesToOpenFor(looseQuantity);
        if (count > 0) OpenPackages(count);
    }

    private void InvalidatePackaging() { WholePackageCount = null; LooseBaseQuantity = null; }

    internal LotBalanceChange AdjustCount(long delta, decimal? unitCost, long? whole, long? loose)
    {
        var packaging = StockPackagingId;
        var conversion = StockPackagingConversion;
        if (whole.HasValue || loose.HasValue)
        {
            if (!PackagingConfirmed || whole is null or < 0 || loose is null or < 0
                || (decimal)whole * conversion + loose != (decimal)QuantityOnHand + delta
                || (decimal)whole * conversion < WholeReservedBaseQuantity
                || loose < QuantityReserved - WholeReservedBaseQuantity)
                throw new DomainException("Số đếm bao nguyên và hàng lẻ không hợp lệ hoặc thấp hơn số đang giữ.");
        }
        var change = delta > 0 ? Increase(delta, unitCost ?? AverageUnitCost
            ?? throw new DomainException("Cần giá vốn khi tăng tồn lô trống.")) : DecreaseAtAverageCost(-delta, false);
        if (whole.HasValue)
        {
            StockPackagingId = packaging; StockPackagingConversion = conversion;
            WholePackageCount = whole; LooseBaseQuantity = loose;
        }
        return change;
    }

    private void EnsurePackagingQuantity(long quantity, InventoryPackagingKind kind, bool reserved)
    {
        if (kind is InventoryPackagingKind.Base or InventoryPackagingKind.Unverified)
        {
            if (PackagingConfirmed) throw new DomainException("Phải chỉ rõ xuất bao nguyên hoặc hàng lẻ của lô đã đối chiếu.");
            return;
        }
        if (!PackagingConfirmed) throw new DomainException("Lô chưa xác nhận đóng gói; cần đối chiếu trước khi bán.");
        var available = kind == InventoryPackagingKind.Whole
            ? reserved ? WholeReservedBaseQuantity : AvailableWholeBaseQuantity
            : reserved ? QuantityReserved - WholeReservedBaseQuantity : AvailableLooseBaseQuantity;
        if (quantity > available || (kind == InventoryPackagingKind.Whole && quantity % StockPackagingConversion!.Value != 0))
            throw new DomainException(kind == InventoryPackagingKind.Whole
                ? "Không đủ bao nguyên khả dụng hoặc số lượng không khớp quy cách bao."
                : "Không đủ hàng lẻ và bao nguyên khả dụng để bán lẻ.");
    }

    public long AvailableQuantity => QuantityOnHand - QuantityReserved;

    // Current Weighted Average Cost per base unit; null when nothing is on hand.
    public decimal? AverageUnitCost =>
        QuantityOnHand > 0 ? CostRounding.RoundUnitCost(TotalCostValue / QuantityOnHand) : null;

    internal void Reserve(long quantity, InventoryPackagingKind kind = InventoryPackagingKind.Base)
    {
        Guard.Positive(quantity);
        if (kind == InventoryPackagingKind.Loose) OpenPackagesFor(quantity);
        EnsurePackagingQuantity(quantity, kind, reserved: false);

        if (quantity > AvailableQuantity)
        {
            throw new DomainException($"Cannot reserve {quantity}; only {AvailableQuantity} available.");
        }

        QuantityReserved += quantity;
        if (kind == InventoryPackagingKind.Whole) WholeReservedBaseQuantity += quantity;
    }

    internal void ReleaseReservation(long quantity, InventoryPackagingKind kind = InventoryPackagingKind.Base)
    {
        Guard.Positive(quantity);

        if (quantity > QuantityReserved || (kind == InventoryPackagingKind.Whole && quantity > WholeReservedBaseQuantity)
            || (kind != InventoryPackagingKind.Whole && quantity > QuantityReserved - WholeReservedBaseQuantity))
        {
            throw new DomainException($"Cannot release {quantity}; only {QuantityReserved} reserved.");
        }

        QuantityReserved -= quantity;
        if (kind == InventoryPackagingKind.Whole) WholeReservedBaseQuantity -= quantity;
    }

    internal LotBalanceChange Increase(long quantity, decimal unitCost, decimal? exactTotalCost = null)
    {
        Guard.Positive(quantity);
        Guard.UnitCost(unitCost);

        var totalCost = exactTotalCost is { } exact ? Guard.UnitCost(exact) : quantity * unitCost;
        if (Math.Abs(totalCost - quantity * unitCost) > (quantity + 1m) * 0.0000005m)
            throw new DomainException("Exact receipt cost must agree with the base-unit cost snapshot.");

        QuantityOnHand = checked(QuantityOnHand + quantity);
        TotalCostValue += totalCost;
        InvalidatePackaging();

        return Snapshot(quantity, unitCost, totalCost);
    }

    internal LotBalanceChange ReceiveLooseStock(long quantity, decimal unitCost, decimal? exactTotalCost = null)
    {
        var known = PackagingConfirmed;
        var packaging = StockPackagingId;
        var conversion = StockPackagingConversion;
        var whole = WholePackageCount;
        var loose = LooseBaseQuantity;
        var change = Increase(quantity, unitCost, exactTotalCost);
        if (known)
        {
            StockPackagingId = packaging; StockPackagingConversion = conversion;
            WholePackageCount = whole; LooseBaseQuantity = checked(loose!.Value + quantity);
        }
        return change;
    }

    // A newly confirmed receipt explicitly declares unopened management packages.
    // Preserve known physical counts; an unknown existing remainder stays unknown.
    internal LotBalanceChange ReceiveWholePackages(long quantity, decimal unitCost, Guid packagingId, long conversion,
        decimal? exactTotalCost = null)
    {
        if (packagingId == Guid.Empty || conversion <= 1 || quantity <= 0 || quantity % conversion != 0)
            throw new DomainException("Số lượng nhập bao nguyên phải khớp quy cách quản lý.");
        var known = (QuantityOnHand == 0 && QuantityReserved == 0)
            || (PackagingConfirmed && StockPackagingId == packagingId && StockPackagingConversion == conversion);
        var whole = known ? WholePackageCount ?? 0 : 0;
        var loose = known ? LooseBaseQuantity ?? 0 : 0;
        var change = Increase(quantity, unitCost, exactTotalCost);
        if (known)
        {
            StockPackagingId = packagingId; StockPackagingConversion = conversion;
            WholePackageCount = checked(whole + quantity / conversion); LooseBaseQuantity = loose;
        }
        return change;
    }

    // SALE (fromReserved) and ADJUSTMENT_OUT (unreserved stock) at current Weighted Average Cost.
    internal LotBalanceChange DecreaseAtAverageCost(long quantity, bool fromReserved,
        InventoryPackagingKind kind = InventoryPackagingKind.Base)
    {
        Guard.Positive(quantity);
        EnsureCanDecrease(quantity, fromReserved);
        if (fromReserved)
        {
            EnsurePackagingQuantity(quantity, kind, reserved: true);
        }
        var unitCost = AverageUnitCost!.Value;
        // Multiply the unrounded ratio, then store six decimals once. The last issue takes the remainder.
        var change = Decrease(quantity, unitCost,
            CostRounding.RoundUnitCost(TotalCostValue * quantity / QuantityOnHand), fromReserved);
        if (fromReserved)
        {
            if (kind == InventoryPackagingKind.Whole)
            {
                WholePackageCount -= quantity / StockPackagingConversion!.Value;
                WholeReservedBaseQuantity -= quantity;
            }
            else if (kind == InventoryPackagingKind.Loose) LooseBaseQuantity -= quantity;
        }
        else InvalidatePackaging();

        return change;
    }

    internal bool CanIssueUnreserved(long quantity, InventoryPackagingKind kind)
    {
        if (!PackagingConfirmed || kind is not (InventoryPackagingKind.Whole or InventoryPackagingKind.Loose))
            return quantity <= AvailableQuantity;
        return kind == InventoryPackagingKind.Whole
            ? PackagesHolding(quantity) <= AvailableWholeBaseQuantity / StockPackagingConversion!.Value
            : quantity <= AvailableLooseBaseQuantity || PackagesToOpenFor(quantity) > 0;
    }

    // Known goods leave a counted lot (a damaged package or loose units): the counts follow and stay confirmed. When only
    // part of a whole package is lost, that package is open and the rest of it is loose stock.
    internal LotBalanceChange IssueUnreserved(long quantity, InventoryPackagingKind kind)
    {
        Guard.Positive(quantity);
        if (!PackagingConfirmed || kind is not (InventoryPackagingKind.Whole or InventoryPackagingKind.Loose))
            return DecreaseAtAverageCost(quantity, fromReserved: false);
        if (!CanIssueUnreserved(quantity, kind))
            throw new DomainException("Không đủ bao nguyên hoặc hàng lẻ chưa giữ chỗ để xuất khỏi lô.");
        if (kind == InventoryPackagingKind.Whole) OpenPackages(PackagesHolding(quantity));
        else OpenPackagesFor(quantity);
        var whole = WholePackageCount;
        var loose = LooseBaseQuantity - quantity;
        var change = DecreaseAtAverageCost(quantity, fromReserved: false);
        WholePackageCount = whole; LooseBaseQuantity = loose;
        return change;
    }

    // The caller names the sealed packages and the loose units that leave. Loose units short of stock open a free package.
    internal bool CanIssueCounted(long wholePackages, long looseQuantity)
    {
        if (!PackagingConfirmed || wholePackages < 0 || looseQuantity < 0) return false;
        var conversion = StockPackagingConversion!.Value;
        var freePackages = AvailableWholeBaseQuantity / conversion;
        return wholePackages <= freePackages
            && (looseQuantity <= AvailableLooseBaseQuantity
                || (looseQuantity - AvailableLooseBaseQuantity + conversion - 1) / conversion <= freePackages - wholePackages);
    }

    internal LotBalanceChange IssueCounted(long wholePackages, long looseQuantity)
    {
        if (!CanIssueCounted(wholePackages, looseQuantity))
            throw new DomainException("Không đủ bao nguyên hoặc hàng lẻ chưa giữ chỗ để xuất khỏi lô.");
        var total = Guard.Positive(checked(wholePackages * StockPackagingConversion!.Value + looseQuantity));
        WholePackageCount -= wholePackages;
        if (looseQuantity > 0) OpenPackagesFor(looseQuantity);
        var whole = WholePackageCount;
        var loose = LooseBaseQuantity - looseQuantity;
        var change = DecreaseAtAverageCost(total, fromReserved: false);
        WholePackageCount = whole; LooseBaseQuantity = loose;
        return change;
    }

    // A stocktake surplus. Staff enter packages plus a remainder smaller than one package, so the counts follow the same
    // form, except loose stock that already exceeded a package or is reserved as loose: that part is left as it was.
    internal LotBalanceChange ReceiveCountedSurplus(long quantity, decimal unitCost)
    {
        Guard.Positive(quantity);
        if (!PackagingConfirmed) return Increase(quantity, unitCost);
        var conversion = StockPackagingConversion!.Value;
        var known = LooseBaseQuantity!.Value;
        var repack = known < conversion ? checked(known + quantity) : quantity;
        if (repack % conversion < QuantityReserved - WholeReservedBaseQuantity) repack = quantity;
        var whole = checked(WholePackageCount!.Value + repack / conversion);
        var loose = checked(known + quantity - repack + repack % conversion);
        var change = Increase(quantity, unitCost);
        WholePackageCount = whole; LooseBaseQuantity = loose;
        return change;
    }

    private long PackagesHolding(long quantity) =>
        quantity / StockPackagingConversion!.Value + (quantity % StockPackagingConversion.Value == 0 ? 0 : 1);

    // Reverses an earlier inflow at that inflow's own unit cost; only unreserved stock can leave.
    internal LotBalanceChange DecreaseAtCost(long quantity, decimal unitCost, decimal? exactTotalCost = null)
    {
        Guard.Positive(quantity);
        Guard.UnitCost(unitCost);
        EnsureCanDecrease(quantity, fromReserved: false);
        var total = exactTotalCost is { } exact ? Guard.UnitCost(exact) : quantity * unitCost;
        if (Math.Abs(total - quantity * unitCost) > (quantity + 1m) * 0.0000005m)
            throw new DomainException("Reversed cost must agree with the original cost snapshot.");
        var change = Decrease(quantity, unitCost, total, fromReserved: false);
        InvalidatePackaging();
        return change;
    }

    private void EnsureCanDecrease(long quantity, bool fromReserved)
    {
        var limit = fromReserved ? QuantityReserved : AvailableQuantity;

        if (quantity > limit)
        {
            var source = fromReserved ? "reserved" : "available";
            throw new DomainException($"Cannot issue {quantity}; only {limit} {source}.");
        }
    }

    private LotBalanceChange Decrease(long quantity, decimal unitCost, decimal totalCost, bool fromReserved)
    {
        // The issuance that empties the Lot takes the exact remaining cost (database design §35.2).
        if (quantity == QuantityOnHand)
        {
            totalCost = TotalCostValue;
        }
        else if (totalCost > TotalCostValue)
        {
            throw new DomainException("Issued cost cannot exceed the Lot's remaining cost value.");
        }

        QuantityOnHand -= quantity;

        if (fromReserved)
        {
            QuantityReserved -= quantity;
        }

        TotalCostValue = QuantityOnHand == 0 ? 0 : TotalCostValue - totalCost;

        return Snapshot(-quantity, unitCost, totalCost);
    }

    private LotBalanceChange Snapshot(long quantityDelta, decimal unitCost, decimal totalCost) =>
        new(quantityDelta, unitCost, totalCost, QuantityOnHand, TotalCostValue);
}
