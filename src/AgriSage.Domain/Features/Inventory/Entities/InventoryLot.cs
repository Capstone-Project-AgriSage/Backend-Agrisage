using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Products.Entities;

namespace AgriSage.Domain.Features.Inventory.Entities;

// Aggregate root for one logical Lot and its Balance. Same Store Product + normalized lot number +
// expiry date = same logical Lot; resolving that identity is done by Application + unique index.
// Every physical change here must be recorded in a posted Stock Movement by the calling use case.
public sealed class InventoryLot : SoftDeletableEntity
{
    private InventoryLot()
    {
    }

    public InventoryLot(
        Guid storeProductId,
        string? lotNumber = null,
        DateOnly? manufacturingDate = null,
        DateOnly? expiryDate = null)
    {
        StoreProductId = storeProductId;
        LotNumber = lotNumber;
        ManufacturingDate = manufacturingDate;
        ExpiryDate = expiryDate;
        Status = InventoryLotStatus.Active;
        Balance = new InventoryLotBalance(Id);
    }

    public Guid StoreProductId { get; private set; }

    public StoreProduct StoreProduct { get; private set; } = null!;

    public string? LotNumber { get; private set; }

    public DateOnly? ManufacturingDate { get; private set; }

    public DateOnly? ExpiryDate { get; private set; }

    public InventoryLotStatus Status { get; private set; }

    public InventoryLotBalance Balance { get; private set; } = null!;

    // No automatic Expired/Depleted transitions; status changes are explicit.
    public void ChangeStatus(InventoryLotStatus status) => Status = status;

    // Align the status with the business date without changing stock or overriding a manual hold.
    public bool ExpireIfDue(DateOnly today)
    {
        if (Status != InventoryLotStatus.Active || ExpiryDate is null || ExpiryDate >= today)
        {
            return false;
        }

        Status = InventoryLotStatus.Expired;
        return true;
    }

    // Expired (expiry_date < today), quarantined, blocked or depleted Lots cannot be reserved, allocated or sold.
    public bool IsEligibleForSale(DateOnly today) =>
        Status == InventoryLotStatus.Active && (ExpiryDate is null || ExpiryDate >= today);

    // Reservation changes quantity_reserved only; no Stock Movement.
    public void Reserve(long quantity, DateOnly today, InventoryPackagingKind kind = InventoryPackagingKind.Base)
    {
        EnsureEligibleForSale(today);
        Balance.Reserve(quantity, kind);
    }

    public void ReleaseReservation(long quantity, InventoryPackagingKind kind = InventoryPackagingKind.Base) => Balance.ReleaseReservation(quantity, kind);

    public void ConfirmPackaging(Guid packagingId, long conversion, long whole, long loose) =>
        Balance.ConfirmPackaging(packagingId, conversion, whole, loose);

    public void OpenPackages(long count, DateOnly today)
    {
        EnsureEligibleForSale(today);
        Balance.OpenPackages(count);
    }

    // STOCK_IN, RETURN_IN, ADJUSTMENT_IN and reversal of an outflow.
    public LotBalanceChange ReceiveStock(long quantity, decimal unitCost, decimal? exactTotalCost = null) =>
        Balance.Increase(quantity, unitCost, exactTotalCost);

    public LotBalanceChange AdjustCount(long delta, decimal? unitCost, long? whole, long? loose) =>
        Balance.AdjustCount(delta, unitCost, whole, loose);

    public LotBalanceChange ReceiveWholePackages(long quantity, decimal unitCost, Guid packagingId, long conversion,
        decimal? exactTotalCost = null) =>
        Balance.ReceiveWholePackages(quantity, unitCost, packagingId, conversion, exactTotalCost);

    public LotBalanceChange ReceiveLooseStock(long quantity, decimal unitCost) => Balance.ReceiveLooseStock(quantity, unitCost);

    // RETURN_IN of a sales return. A lot whose whole/loose counts are known keeps them: goods sold in whole management
    // packages come back as whole packages, anything smaller as loose stock. Only a lot that was never counted stays
    // unknown. (A plain ReceiveStock would wipe the counts and leave the lot unsellable until it is counted again.)
    public LotBalanceChange ReceiveReturnedStock(long quantity, decimal unitCost, long soldConversionToBase, decimal? exactTotalCost = null)
    {
        if (!Balance.PackagingConfirmed) return Balance.Increase(quantity, unitCost, exactTotalCost);
        var conversion = Balance.StockPackagingConversion!.Value;
        return soldConversionToBase % conversion == 0 && quantity % conversion == 0
            ? Balance.ReceiveWholePackages(quantity, unitCost, Balance.StockPackagingId!.Value, conversion, exactTotalCost)
            : Balance.ReceiveLooseStock(quantity, unitCost, exactTotalCost);
    }

    // SALE: issues previously reserved quantity at the current Weighted Average Cost.
    public LotBalanceChange IssueReserved(long quantity, DateOnly today, InventoryPackagingKind kind = InventoryPackagingKind.Base)
    {
        EnsureEligibleForSale(today);
        return Balance.DecreaseAtAverageCost(quantity, fromReserved: true, kind);
    }

    // ADJUSTMENT_OUT: issues unreserved quantity at the current Weighted Average Cost.
    // Naming the packaging kind keeps a counted lot counted; without it the lot must be counted again before it sells.
    public LotBalanceChange IssueUnreserved(long quantity, InventoryPackagingKind kind = InventoryPackagingKind.Base) =>
        Balance.IssueUnreserved(quantity, kind);

    public bool CanIssueCounted(long wholePackages, long looseQuantity) => Balance.CanIssueCounted(wholePackages, looseQuantity);

    public LotBalanceChange IssueCounted(long wholePackages, long looseQuantity) => Balance.IssueCounted(wholePackages, looseQuantity);

    public LotBalanceChange ReceiveCountedSurplus(long quantity, decimal unitCost) => Balance.ReceiveCountedSurplus(quantity, unitCost);

    public bool CanIssueUnreserved(long quantity, InventoryPackagingKind kind) => Balance.CanIssueUnreserved(quantity, kind);

    // Reversal of an inflow (e.g. STOCK_IN) at that inflow's unit cost.
    public LotBalanceChange RemoveStockAtCost(long quantity, decimal unitCost, decimal? exactTotalCost = null) =>
        Balance.DecreaseAtCost(quantity, unitCost, exactTotalCost);

    private void EnsureEligibleForSale(DateOnly today)
    {
        if (!IsEligibleForSale(today))
        {
            throw new DomainException(
                $"Inventory lot '{LotNumber ?? Id.ToString()}' is not eligible for sale (status {Status}, expiry {ExpiryDate}).");
        }
    }
}
