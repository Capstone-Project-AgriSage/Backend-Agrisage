namespace AgriSage.Application.Features.Inventory;

// Master-data corrections must never rewrite the conversion recorded on an old receipt or plan.
public static class InventoryPackagingSnapshots
{
    public static StockDisplayPackaging? ForTransaction(StockDisplayPackaging? current, string unitCode, long conversion)
    {
        var configured = current?.Levels?.FirstOrDefault(l => l.UnitCode.Equals(unitCode, StringComparison.OrdinalIgnoreCase));
        if (current is null || configured is null || configured.ConversionToBase == conversion || conversion <= 0) return current;
        var levels = current.Levels!.Where(l => !l.UnitCode.Equals(unitCode, StringComparison.OrdinalIgnoreCase))
            .Append(new StockPackagingLevel(unitCode, conversion, null)).OrderBy(l => l.ConversionToBase).ToArray();
        return new(unitCode, conversion, levels, current.BasePackagingName, true);
    }
}
