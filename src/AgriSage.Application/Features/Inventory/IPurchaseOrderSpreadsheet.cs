namespace AgriSage.Application.Features.Inventory;

public interface IPurchaseOrderSpreadsheet
{
    byte[] Create(PurchasePlanView plan, string? storeName = null);
}
