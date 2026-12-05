using AgriSage.Application.Features.Inventory;

namespace AgriSage.UnitTests.Domain.Features.Inventory;

public sealed class PackagingSnapshotTests
{
    private static StockDisplayPackaging Current() => new("CARTON", 200,
        [new("PACK", 1, "Gói 1 g"), new("BOX", 20, "Hộp 20 gói"), new("CARTON", 200, "Thùng 10 hộp")], "Gói 1 g");

    [Fact]
    public void Current_packaging_correction_does_not_relabel_old_receipt_as_two_hundred_packets()
    {
        var current = Current();
        var historical = InventoryPackagingSnapshots.ForTransaction(current, "CARTON", 400)!;
        Assert.True(historical.IsHistoricalSnapshot);
        Assert.Equal(400, historical.ConversionToBase);
        Assert.Equal(400, historical.Levels!.Single(l => l.UnitCode == "CARTON").ConversionToBase);
        Assert.Null(historical.Levels!.Single(l => l.UnitCode == "CARTON").PackagingName);
        Assert.Equal(20, historical.Levels!.Single(l => l.UnitCode == "BOX").ConversionToBase);
        Assert.Equal(200, current.ConversionToBase);
        Assert.Equal("Gói 1 g", historical.BasePackagingName);
    }

    [Theory]
    [InlineData("PACK", 1)]
    [InlineData("BOX", 20)]
    [InlineData("CARTON", 200)]
    public void Matching_document_conversions_keep_the_configured_hierarchy(string unit, long conversion)
    {
        var current = Current();
        Assert.Same(current, InventoryPackagingSnapshots.ForTransaction(current, unit, conversion));
    }
}
