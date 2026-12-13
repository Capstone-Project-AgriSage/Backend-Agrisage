using System.Net;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Permissions;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Domain.Features.Stores.Enums;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

public sealed class CounterSaleProductTests(StaffHttpTests.StaffApiFactory factory) : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [CreditDbFact]
    public async Task Product_read_combines_prices_and_fresh_stock_and_rejects_other_store_or_unsellable_products()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        using var scope = e.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<CounterSaleProductService>();
        var today = BusinessCalendar.Today(e.Clock.UtcNow);
        var lot = await db.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == e.LotId, Token);
        lot.Reserve(7, today);
        var expired = new InventoryLot(e.StoreProductId, "EXPIRED", expiryDate: today.AddDays(-1));
        expired.ReceiveStock(100, 1m);
        var blocked = new InventoryLot(e.StoreProductId, "BLOCKED", expiryDate: today.AddYears(1));
        blocked.ReceiveStock(100, 1m); blocked.ChangeStatus(InventoryLotStatus.Blocked);
        var store = new Store("OTHER", "Other", "Address", "Province", status: StoreStatus.Inactive);
        var sp = await db.StoreProducts.SingleAsync(p => p.Id == e.StoreProductId, Token);
        var foreign = new StoreProduct(store.Id, sp.ProductId);
        db.AddRange(expired, blocked, store, foreign);
        await db.SaveChangesAsync(Token);
        var value = lot.Balance.TotalCostValue;

        var response = await service.GetAsync(e.StoreProductId, Token);
        Assert.Equal(e.StoreProductId, response.Product.Id);
        Assert.Equal(1_000_000m, response.Product.Packagings.Single().Price);
        Assert.Equal(993, response.Stock.Single().AvailableQuantity);
        Assert.False(response.Stock.Single().HasUnconfirmedLots);
        Assert.Equal(7, lot.Balance.QuantityReserved);
        Assert.Equal(value, lot.Balance.TotalCostValue);
        Assert.False(db.ChangeTracker.HasChanges());

        lot.Reserve(3, today); await db.SaveChangesAsync(Token);
        Assert.Equal(990, (await service.GetAsync(e.StoreProductId, Token)).Stock.Single().AvailableQuantity);
        await Assert.ThrowsAsync<NotFoundException>(() => service.GetAsync(foreign.Id, Token));
        sp.MarkNotSellable(); await db.SaveChangesAsync(Token);
        await Assert.ThrowsAsync<NotFoundException>(() => service.GetAsync(e.StoreProductId, Token));
    }

    [CreditDbFact]
    public async Task Physical_packaging_counts_reuse_FEFO_and_report_unconfirmed_and_empty_stock()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        using var scope = e.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<CounterSaleProductService>();
        var today = BusinessCalendar.Today(e.Clock.UtcNow);
        var sp = await db.StoreProducts.Include(p => p.Product).SingleAsync(p => p.Id == e.StoreProductId, Token);
        var boxUnit = new Unit("POS_BOX", "Box"); db.Add(boxUnit);
        var box = sp.Product.AddPackaging(boxUnit.Id, 10, false, true, true, "ACTIVE", "Box 10 bottles");
        var lot = await db.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == e.LotId, Token);
        lot.ConfirmPackaging(box.Id, 10, 90, 100);
        lot.Reserve(20, today, InventoryPackagingKind.Whole);
        lot.Reserve(7, today, InventoryPackagingKind.Loose);
        var second = new InventoryLot(e.StoreProductId, "SECOND", expiryDate: today.AddYears(1));
        second.ReceiveStock(25, 1m); second.ConfirmPackaging(box.Id, 10, 2, 5);
        var unknown = new InventoryLot(e.StoreProductId, "UNKNOWN", expiryDate: today.AddYears(1));
        unknown.ReceiveStock(100, 1m);
        db.AddRange(second, unknown); await db.SaveChangesAsync(Token);

        var response = await service.GetAsync(e.StoreProductId, Token);
        Assert.Equal(90, response.Stock.Single(s => s.ProductPackagingId == box.Id).AvailableQuantity);
        Assert.Equal(998, response.Stock.Single(s => s.ProductPackagingId == e.PackagingId).AvailableQuantity);
        Assert.All(response.Stock, s => Assert.True(s.HasUnconfirmedLots));
        // Automatic package opening is reflected in availability without mutating physical counts during the read.
        var urgent = new InventoryLot(e.StoreProductId, "URGENT", expiryDate: today.AddDays(2));
        urgent.ReceiveStock(10, 1m); urgent.ConfirmPackaging(box.Id, 10, 1, 0);
        db.Add(urgent); await db.SaveChangesAsync(Token);
        response = await service.GetAsync(e.StoreProductId, Token);
        Assert.Equal(1008, response.Stock.Single(s => s.ProductPackagingId == e.PackagingId).AvailableQuantity);
        Assert.Equal(91, response.Stock.Single(s => s.ProductPackagingId == box.Id).AvailableQuantity);
        Assert.Equal(90, lot.Balance.WholePackageCount);
        Assert.Equal(100, lot.Balance.LooseBaseQuantity);
        foreach (var item in new[] { lot, second, unknown, urgent }) item.ChangeStatus(InventoryLotStatus.Blocked);
        await db.SaveChangesAsync(Token);
        Assert.All((await service.GetAsync(e.StoreProductId, Token)).Stock, s => {
            Assert.Equal(0, s.AvailableQuantity); Assert.False(s.HasUnconfirmedLots);
        });
    }

    [CreditDbFact]
    public async Task POS_permission_allows_counts_without_inventory_read_and_preserves_the_public_catalog_contract()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        await using var host = Start(factory, e);
        var staff = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "POS staff", Token);
        using (var scope = e.Scope()) {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var role = await db.Roles.SingleAsync(r => r.Code == RoleCode.SalesStaff, Token);
            var permission = PermissionCatalog.ByCode["INVENTORY.READ"].Id;
            (await db.RolePermissions.SingleAsync(p => p.RoleId == role.Id && p.PermissionId == permission, Token)).SetGrant(false);
            await db.SaveChangesAsync(Token);
        }
        using var client = await host.ClientAsync(staff, "SALES_STAFF", Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/inventory/lots", Token)).StatusCode);
        var response = await OkAsync(await client.GetAsync($"/api/counter-sales/products/{e.StoreProductId}", Token), Token);
        Assert.Equal(1000, response.GetProperty("stock")[0].GetProperty("availableQuantity").GetInt64());
        Assert.False(response.ToString().Contains("unitCost", StringComparison.OrdinalIgnoreCase));
        using var anonymous = host.App.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/counter-sales/products/{e.StoreProductId}", Token)).StatusCode);
        var publicProduct = await OkAsync(await anonymous.GetAsync($"/api/catalog/products/{e.StoreProductId}", Token), Token);
        Assert.False(publicProduct.TryGetProperty("stock", out _));
        using var farmer = await host.ClientAsync(e.FarmerUserId, "FARMER", Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await farmer.GetAsync($"/api/counter-sales/products/{e.StoreProductId}", Token)).StatusCode);
        using (var scope = e.Scope()) {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var role = await db.Roles.SingleAsync(r => r.Code == RoleCode.SalesStaff, Token);
            var permission = PermissionCatalog.ByCode["COUNTER_SALES.PREVIEW"].Id;
            (await db.RolePermissions.SingleAsync(p => p.RoleId == role.Id && p.PermissionId == permission, Token)).SetGrant(false);
            await db.SaveChangesAsync(Token);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/counter-sales/products/{e.StoreProductId}", Token)).StatusCode);
    }
}
