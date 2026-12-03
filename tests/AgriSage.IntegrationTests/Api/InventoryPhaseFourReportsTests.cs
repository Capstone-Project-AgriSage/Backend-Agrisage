using AgriSage.Application.Common;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

public sealed class InventoryPhaseFourReportsTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact]
    public async Task Stock_card_uses_posted_ledger_and_export_uses_filtered_physical_stock()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var client = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var today = BusinessCalendar.Today(host.Clock.UtcNow);
        using (var scope = fixture.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var product = await db.StoreProducts.SingleAsync(p => p.Id == fixture.StoreProductId, token);
            product.ConfigureMaximumStock(980);
            var category = await db.Products.Where(p => p.Id == product.ProductId).Select(p => p.CategoryId).SingleAsync(token);
            var bottle = await db.Units.SingleAsync(u => u.Code == "BOTTLE", token);
            var ml = new Unit("ML", "Mililit");
            var carton = new Unit("CARTON", "Thùng");
            var measured = new Product(category, "VOLUME", "Sản phẩm theo ml", description: "Quy cách chai");
            measured.AddPackaging(ml.Id, 1, true, false, false, "ACTIVE");
            measured.AddPackaging(bottle.Id, 100, false, true, true, "ACTIVE", "Chai 100 ml");
            measured.AddPackaging(carton.Id, 1000, false, true, true, "ACTIVE", "Thùng 1.000 ml");
            db.AddRange(ml, carton, measured, new StoreProduct(fixture.StoreId, measured.Id));
            var lot = await db.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == fixture.LotId, token);
            var received = BusinessCalendar.StartOfDay(today.AddDays(-20));
            var actor = fixture.User.UserId.Value;
            var inbound = new StockMovement(fixture.StoreId, "QA-IN", StockMovementType.StockIn, received, actor);
            inbound.AddItem(lot.Id, new(1000, 100_000, 100_000_000, 1000, 100_000_000));
            inbound.Post(actor, received);
            var sold = BusinessCalendar.StartOfDay(today.AddDays(-5));
            var outbound = new StockMovement(fixture.StoreId, "QA-OUT", StockMovementType.Sale, sold, actor);
            outbound.AddItem(lot.Id, lot.IssueUnreserved(10));
            outbound.Post(actor, sold);
            var cancelledAt = BusinessCalendar.StartOfDay(today);
            var badReceipt = new StockMovement(fixture.StoreId, "QA-BAD-IN", StockMovementType.StockIn, cancelledAt, actor);
            badReceipt.AddItem(lot.Id, lot.ReceiveStock(5, 100_000));
            badReceipt.Post(actor, cancelledAt);
            badReceipt.MarkReversed();
            var reversal = new StockMovement(fixture.StoreId, "QA-REV", StockMovementType.Reversal, cancelledAt, actor,
                reversalOfMovementId: badReceipt.Id);
            reversal.AddItem(lot.Id, lot.RemoveStockAtCost(5, 100_000));
            reversal.Post(actor, cancelledAt);
            db.StockMovements.AddRange(inbound, outbound, badReceipt, reversal);
            await db.SaveChangesAsync(token);
        }

        var alerts = await OkAsync(await client.GetAsync("/api/inventory/alerts?type=OVERSTOCK", token), token);
        Assert.Equal(980, alerts.GetProperty("items")[0].GetProperty("maxStockLevelBase").GetInt64());
        var card = await OkAsync(await client.GetAsync($"/api/inventory/stock-card?storeProductId={fixture.StoreProductId}" +
            $"&fromDate={today.AddDays(-25):yyyy-MM-dd}&toDate={today.AddDays(-1):yyyy-MM-dd}&page=2&pageSize=1", token), token);
        Assert.Equal(2, card.GetProperty("totalCount").GetInt64());
        Assert.Equal(1000, card.GetProperty("totalInBaseQuantity").GetInt64());
        Assert.Equal(10, card.GetProperty("totalOutBaseQuantity").GetInt64());
        Assert.Equal(990, card.GetProperty("lines")[0].GetProperty("balanceBaseQuantity").GetInt64());
        Assert.Equal("Owner", card.GetProperty("lines")[0].GetProperty("operatorName").GetString());

        var summary = await OkAsync(await client.GetAsync("/api/inventory/stock-summary?search=VOLUME", token), token);
        var measuredStock = summary.GetProperty("items")[0];
        Assert.Equal("ML", measuredStock.GetProperty("baseUnit").GetString());
        Assert.Equal("BOTTLE", measuredStock.GetProperty("displayPackaging").GetProperty("unitCode").GetString());
        Assert.Equal(100, measuredStock.GetProperty("displayPackaging").GetProperty("conversionToBase").GetInt64());
        Assert.Equal("Quy cách chai", measuredStock.GetProperty("description").GetString());

        using var export = await client.GetAsync("/api/inventory/stock-summary/export?search=SKU", token);
        export.EnsureSuccessStatusCode();
        using var book = new XLWorkbook(await export.Content.ReadAsStreamAsync(token));
        Assert.Equal(990, book.Worksheet("Tồn kho").Cell(3, 4).GetValue<long>());
        Assert.Equal(980, book.Worksheet("Tồn kho").Cell(3, 8).GetValue<long>());
    }
}
