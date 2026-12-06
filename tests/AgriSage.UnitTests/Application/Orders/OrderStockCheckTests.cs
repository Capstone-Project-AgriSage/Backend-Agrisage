using AgriSage.Application.Features.Orders;

namespace AgriSage.UnitTests.Application.Orders;

// 2026-12-06: the stock status of a cart or order line, the same for the cart, checkout and a new payOS link.
public sealed class OrderStockCheckTests
{
    private static readonly Guid Fungicide = Guid.NewGuid();
    private static readonly Guid Fertilizer = Guid.NewGuid();

    private static OrderStockCheck.Demand Line(Guid product, long quantity, long conversion, string packaging) =>
        new(product, quantity * conversion, conversion, "Sản phẩm", packaging);

    [Fact]
    public void A_line_the_stock_covers_is_enough_and_has_no_note()
    {
        var stock = OrderStockCheck.Evaluate([Line(Fungicide, 2, 6, "Hộp 6 chai")], new Dictionary<Guid, long> { [Fungicide] = 12 });

        Assert.Equal(new OrderStockCheck.LineStock("ENOUGH", null), Assert.Single(stock));
    }

    [Fact]
    public void A_short_line_says_how_many_whole_packagings_are_left()
    {
        var stock = OrderStockCheck.Evaluate([Line(Fungicide, 3, 6, "Hộp 6 chai")], new Dictionary<Guid, long> { [Fungicide] = 13 });

        Assert.Equal(new OrderStockCheck.LineStock("NOT_ENOUGH", "Cửa hàng chỉ còn đủ 2 Hộp 6 chai."), Assert.Single(stock));
    }

    [Fact]
    public void Less_than_one_packaging_left_says_so()
    {
        var stock = OrderStockCheck.Evaluate([Line(Fertilizer, 1, 50, "Bao 50 kg")], new Dictionary<Guid, long> { [Fertilizer] = 20 });

        Assert.Equal("Cửa hàng không còn đủ 1 Bao 50 kg.", Assert.Single(stock).Note);
    }

    [Fact]
    public void No_sellable_stock_is_out_of_stock()
    {
        var stock = OrderStockCheck.Evaluate([Line(Fertilizer, 1, 50, "Bao 50 kg")], new Dictionary<Guid, long>());

        Assert.Equal(new OrderStockCheck.LineStock("OUT_OF_STOCK", "Cửa hàng đã hết hàng."), Assert.Single(stock));
    }

    [Fact]
    public void Lines_of_one_product_share_its_stock_and_other_products_are_checked_on_their_own()
    {
        var stock = OrderStockCheck.Evaluate(
            [Line(Fertilizer, 1, 50, "Bao 50 kg"), Line(Fertilizer, 25, 1, "kg"), Line(Fungicide, 1, 6, "Hộp 6 chai")],
            new Dictionary<Guid, long> { [Fertilizer] = 60, [Fungicide] = 6 });

        Assert.Equal(["NOT_ENOUGH", "NOT_ENOUGH", "ENOUGH"], stock.Select(s => s.Status));
        Assert.StartsWith("Các quy cách của sản phẩm này", stock[0].Note);
    }
}
