using AgriSage.Application.Features.Orders;

namespace AgriSage.UnitTests.Application.Orders;

public class PurchasableStockTests
{
    [Fact]
    public void Loose_sales_cannot_skip_an_earlier_sealed_lot_but_whole_bags_remain_buyable()
    {
        var product = Guid.NewGuid(); var bag = Guid.NewGuid(); var kilogram = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var stock = new PurchasableStock.Snapshot([
            new(Guid.NewGuid(), product, new(2028, 5, 31), now, 11600, bag, 50, 11600, 0, true),
            new(Guid.NewGuid(), product, new(2028, 12, 4), now, 49, bag, 50, 0, 49, true)
        ]);
        Assert.Equal(232, stock.Quantity(product, bag, 50));
        Assert.Equal(0, stock.Quantity(product, kilogram, 1));
        var line = Assert.Single(stock.Check([new(product, 1, 1, "Urê", "kg", kilogram)]));
        Assert.Equal(OrderStockCheck.OutOfStock, line.Status);
        Assert.Equal(0, line.AvailableQuantity);
    }

    [Fact]
    public void Opening_the_earlier_bag_makes_its_loose_stock_purchasable()
    {
        var product = Guid.NewGuid(); var bag = Guid.NewGuid();
        var stock = new PurchasableStock.Snapshot([
            new(Guid.NewGuid(), product, null, DateTimeOffset.UtcNow, 150, bag, 50, 100, 50, true)
        ]);
        Assert.Equal(2, stock.Quantity(product, bag, 50));
        Assert.Equal(50, stock.Quantity(product, Guid.NewGuid(), 1));
    }

    [Fact]
    public void Mixed_packaging_cannot_spend_the_same_stock_twice_and_other_products_stay_available()
    {
        var product = Guid.NewGuid(); var other = Guid.NewGuid();
        var stock = new PurchasableStock.Snapshot([
            new(Guid.NewGuid(), product, null, DateTimeOffset.UtcNow, 60),
            new(Guid.NewGuid(), other, null, DateTimeOffset.UtcNow, 12)
        ]);
        var lines = stock.Check([new(product, 50, 50, "A", "bao"), new(product, 25, 1, "A", "kg"), new(other, 12, 6, "B", "hộp")]);
        Assert.Equal(["NOT_ENOUGH", "NOT_ENOUGH", "ENOUGH"], lines.Select(l => l.Status));
        Assert.Equal(2, lines[2].AvailableQuantity);
    }

    [Fact]
    public void A_previously_buyable_line_becomes_out_of_stock_when_available_stock_disappears()
    {
        var product = Guid.NewGuid();
        var demand = new OrderStockCheck.Demand(product, 2, 1, "A", "chai");
        var stocked = new PurchasableStock.Snapshot([new(Guid.NewGuid(), product, null, DateTimeOffset.UtcNow, 3)]);
        Assert.Equal("ENOUGH", Assert.Single(stocked.Check([demand])).Status);
        var depleted = new PurchasableStock.Snapshot([]);
        var line = Assert.Single(depleted.Check([demand]));
        Assert.Equal("OUT_OF_STOCK", line.Status);
        Assert.Equal(0, line.AvailableQuantity);
    }
}
