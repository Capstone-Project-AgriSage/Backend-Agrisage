namespace AgriSage.Application.Features.Inventory;

// Share the stock overview's unit policy with planning configuration. Physical quantities remain in base units.
public static class InventoryDisplayUnits
{
    public static readonly string[] MeasuredUnits = ["KG", "GRAM", "LITER", "ML"];

    public static StockDisplayPackaging? Packaging(string baseUnit, StockDisplayPackaging? candidate) =>
        MeasuredUnits.Contains(baseUnit) ? candidate : null;
}
