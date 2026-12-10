using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Permissions;
using AgriSage.Application.Features.Reports;
using AgriSage.Application.Features.Products.Dtos.Requests;
using AgriSage.Application.Features.Products.Services;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AgriSage.IntegrationTests.Infrastructure.Inventory;

public class ReplenishmentDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private sealed class Clock : IDateTimeProvider { public DateTimeOffset UtcNow => new(2026, 11, 2, 5, 0, 0, TimeSpan.Zero); }
    [RealDbFact]
    public async Task Planning_queries_rules_risk_and_paging_work_on_the_reviewed_schema_without_touching_public_data()
    {
        await using var session = await RealDb.Session.StartAsync();
        await using var db = session.NewContext();
        var schema = "inventory_planning_" + Guid.NewGuid().ToString("N");
        var setup = "CREATE SCHEMA " + schema + "; SET LOCAL search_path TO " + schema + ";";
        await db.Database.ExecuteSqlRawAsync(setup, Token);
        var script = db.GetService<IMigrator>().GenerateScript(null, null, MigrationsSqlGenerationOptions.NoTransactions);
        await db.Database.ExecuteSqlRawAsync(script, Token);
        var (user, store, _) = await session.SeedAsync(db);
        session.CurrentUser.Role = "STORE_OWNER";
        var today = new DateOnly(2026, 11, 2);
        var category = new Category("PLAN", "Planning category");
        var unit = new Unit("BOTTLE", "Chai");
        var box = new Unit("BOX", "Thùng");
        var p = new Product(category.Id, "PLAN-A", "Planning A");
        p.AddPackaging(unit.Id, 1, true, false, true, "ACTIVE");
        p.AddPackaging(box.Id, 12, false, true, false, "ACTIVE");
        var product = new StoreProduct(store.Id, p.Id, minStockLevelBase: 30);
        product.ConfigureReplenishment(true, 80, 4, 10, 10);
        var lot = new InventoryLot(product.Id, "PLAN-LOT", expiryDate: today.AddDays(5));
        db.AddRange(category, unit, box, p, product, lot);
        void Movement(string number, StockMovementType type, DateTimeOffset at, AgriSage.Domain.Features.Inventory.LotBalanceChange change) {
            var movement = new StockMovement(store.Id, number, type, at, user.Id);
            movement.AddItem(lot.Id, change); movement.Post(user.Id, at); db.Add(movement);
        }
        Movement("PLAN-IN", StockMovementType.StockIn, BusinessCalendar.StartOfDay(today.AddDays(-35)), lot.ReceiveStock(170, 10));
        foreach (var day in new[] { -30, -20, -10 }) Movement("PLAN-SALE" + day, StockMovementType.Sale,
            BusinessCalendar.StartOfDay(today.AddDays(day)), lot.IssueUnreserved(50));
        await db.SaveChangesAsync(Token);
        var clock = new Clock();
        var planningData = new InventoryPlanningData(db, clock);
        var products = new StoreProductService(db, new NpgsqlErrorClassifier());
        var beforeSettings = await products.GetAsync(product.Id, Token);
        Assert.Equal(80, beforeSettings.Replenishment!.TargetStockLevelBase);
        var afterLegacyUpdate = await products.UpdateAsync(product.Id, new UpdateStoreProductRequest(null, 30), Token);
        Assert.Equal(beforeSettings.Replenishment, afterLegacyUpdate.Replenishment);
        var service = new ReplenishmentService(planningData, db);
        var result = await service.GetAsync("suggestions", new() { Search = "PLAN-A", PageSize = 1 }, Token);
        var row = Assert.Single(result.Items);
        Assert.Equal(20, row.SellableBaseQuantity);
        Assert.Equal(60, row.SuggestedBaseQuantity);
        Assert.Equal(5, row.SuggestedPurchaseQuantity);
        Assert.Equal("SUFFICIENT", row.DataStatus);
        Assert.Equal(30, row.Forecast.Count);
        Assert.Contains("LOW_STOCK", row.ReasonCodes);
        var fixedPreview = await service.PreviewAsync(product.Id,
            new(4, 10, 10, Method: "MIN_MAX", MinStockLevelBase: 30, TargetStockLevelBase: 80), Token);
        Assert.Equal("MIN_MAX", fixedPreview.Item.Method);
        Assert.Equal(30, fixedPreview.OrderThresholdBaseQuantity);
        Assert.Equal(0, fixedPreview.EffectiveSafetyStockBase);
        Assert.Equal(row.TargetBaseQuantity, fixedPreview.Item.TargetBaseQuantity);
        Assert.Equal(row.SuggestedBaseQuantity, fixedPreview.Item.SuggestedBaseQuantity);
        var clearedTarget = await service.PreviewAsync(product.Id,
            new(4, 10, 10, Method: "MIN_MAX", MinStockLevelBase: 30), Token);
        Assert.Equal(30, clearedTarget.Item.TargetBaseQuantity);
        Assert.Equal(12, clearedTarget.Item.SuggestedBaseQuantity);
        Assert.Equal(beforeSettings.Replenishment, (await products.GetAsync(product.Id, Token)).Replenishment);
        var preview = await service.PreviewAsync(product.Id, new(7, 10, 14), Token);
        var daily = 150m / 35;
        Assert.Equal(daily * 7 + 10, preview.OrderThresholdBaseQuantity);
        Assert.Equal((long)decimal.Ceiling(daily * 21 + 10), preview.Item.TargetBaseQuantity);
        Assert.Equal(84, preview.Item.SuggestedBaseQuantity);
        Assert.Equal(beforeSettings.Replenishment, (await products.GetAsync(product.Id, Token)).Replenishment);
        Assert.Equal(20, lot.Balance.QuantityOnHand);
        Assert.False(db.ChangeTracker.HasChanges());
        var autoPreview = await service.PreviewAsync(product.Id, new(7, 10, 14, AutoSafetyStock: true), Token);
        Assert.Equal((long)decimal.Ceiling(daily * 7), autoPreview.EffectiveSafetyStockBase);
        var automatic = await products.UpdateAsync(product.Id, new(null, 30,
            new(true, 80, 7, 10, 14, "DEMAND_BASED", AutoSafetyStock: true)), Token);
        Assert.True(automatic.Replenishment!.AutoSafetyStock);
        var automaticForecast = Assert.Single((await service.GetAsync("forecast", new() { StoreProductId = product.Id }, Token)).Items);
        Assert.Equal(autoPreview.Item.TargetBaseQuantity, automaticForecast.TargetBaseQuantity);
        Assert.Equal(autoPreview.Item.SuggestedBaseQuantity, automaticForecast.SuggestedBaseQuantity);
        Assert.Equal(10, automatic.Replenishment.SafetyStockBase);
        await products.UpdateAsync(product.Id, new(beforeSettings.StoreSku, beforeSettings.MinStockLevelBase,
            beforeSettings.Replenishment! with { AutoSafetyStock = false }), Token);
        product.ConfigureReplenishment(false, 80, 4, 10, 10);
        await db.SaveChangesAsync(Token);
        Assert.Equal(84, (await service.PreviewAsync(product.Id, new(7, 10, 14), Token)).Item.SuggestedBaseQuantity);
        Assert.False((await products.GetAsync(product.Id, Token)).Replenishment!.Enabled);
        product.ConfigureReplenishment(true, 80, 4, 10, 10);
        await db.SaveChangesAsync(Token);
        await products.UpdateAsync(product.Id, new(null, 20, new(true, 80, 4, 10, 10, "MIN_MAX")), Token);
        Assert.Empty((await service.GetAsync("suggestions", new() { Search = "PLAN-A" }, Token)).Items);
        await products.UpdateAsync(product.Id, new(null, 30, new(true, 80, 4, 10, 10, "MIN_MAX")), Token);
        var overview = new InventoryService(db, clock, new RowLockService(db));
        Assert.Empty((await overview.GetStockSummaryAsync(new() { Search = "PLAN-A", HasSellableStock = false }, Token)).Items);
        lot.ChangeStatus(InventoryLotStatus.Blocked);
        await db.SaveChangesAsync(Token);
        Assert.Single((await overview.GetAlertsAsync(new() { Search = "PLAN-A", Type = "OUT_OF_STOCK" }, Token)).Items);
        Assert.Single((await overview.GetStockSummaryAsync(new() { Search = "PLAN-A", HasStock = true, HasSellableStock = false }, Token)).Items);
        lot.ChangeStatus(InventoryLotStatus.Active);
        var empty = new Product(category.Id, "PLAN-B", "Planning B");
        empty.AddPackaging(unit.Id, 1, true, true, true, "ACTIVE");
        var emptyStoreProduct = new StoreProduct(store.Id, empty.Id);
        db.AddRange(empty, emptyStoreProduct);
        await db.SaveChangesAsync(Token);
        var unavailable = Assert.Single((await service.GetAsync("suggestions", new() { Search = "PLAN-B" }, Token)).Items);
        Assert.Null(unavailable.AverageDailySales);
        Assert.Null(unavailable.SuggestedBaseQuantity);
        Assert.Null(unavailable.ExpectedDemandBaseQuantity);
        Assert.Contains("NEEDS_CONFIGURATION", unavailable.ReasonCodes);
        var unknownPreview = await service.PreviewAsync(emptyStoreProduct.Id, new(7, 0, 14), Token);
        Assert.Null(unknownPreview.Item.SuggestedBaseQuantity);
        var fallbackPreview = await service.PreviewAsync(emptyStoreProduct.Id, new(7, 0, 14, 100), Token);
        Assert.Null(fallbackPreview.Item.AverageDailySales);
        Assert.Equal(100, fallbackPreview.Item.SuggestedBaseQuantity);
        var fallbackSettings = await products.UpdateAsync(emptyStoreProduct.Id, new(null, null,
            new(Method: "DEMAND_BASED", FallbackMinStockLevelBase: 100)), Token);
        Assert.Equal(100, fallbackSettings.Replenishment!.FallbackMinStockLevelBase);
        var sparseHistory = Assert.Single((await service.GetAsync("suggestions", new() { Search = "PLAN-B" }, Token)).Items);
        Assert.Equal("INSUFFICIENT_HISTORY", sparseHistory.DataStatus);
        Assert.Equal(100, sparseHistory.SuggestedBaseQuantity);
        Assert.Contains("LOW_STOCK", sparseHistory.ReasonCodes);
        Assert.Empty(sparseHistory.Forecast);
        Assert.Single((await overview.GetAlertsAsync(new() { Search = "PLAN-B", Type = "OUT_OF_STOCK" }, Token)).Items);
        var firstPage = await service.GetAsync("suggestions", new() { Search = "PLAN-", PageSize = 1 }, Token);
        var secondPage = await service.GetAsync("suggestions", new() { Search = "PLAN-", PageSize = 1, Page = 2 }, Token);
        Assert.Equal(2, firstPage.TotalCount);
        Assert.Equal(2, firstPage.Summary.TotalProducts);
        Assert.Equal(1, firstPage.Summary.OutOfStock);
        Assert.NotEqual(firstPage.Items[0].StoreProductId, secondPage.Items[0].StoreProductId);
        var otherSeasonal = new Product(category.Id, "PLAN-0", "Planning medium priority");
        otherSeasonal.AddPackaging(unit.Id, 1, true, true, true, "ACTIVE");
        var otherSeasonalProduct = new StoreProduct(store.Id, otherSeasonal.Id);
        db.AddRange(otherSeasonal, otherSeasonalProduct);
        await db.SaveChangesAsync(Token);
        var audit = new AuditTrail(db, session.CurrentUser, clock);
        var rules = new SeasonalRuleService(db, clock, session.CurrentUser, audit, new RowLockService(db));
        var saved = await rules.SaveAsync(null, new("Prepare", "RICE", "Test", today.AddDays(14), today.AddDays(20),
            14, [new(product.Id, 200, "LOW"), new(otherSeasonalProduct.Id, 100)]), Token);
        Assert.Equal(unit.Code, Assert.Single(saved.Items, item => item.StoreProductId == product.Id).BaseUnit);
        Assert.Equal("MEDIUM", Assert.Single(saved.Items, item => item.StoreProductId == otherSeasonalProduct.Id).Priority);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE inventory_seasonal_rules SET demand_factor = {5m} WHERE id = {saved.Id}", Token);
        var overlapping = await rules.SaveAsync(null, new("Overlap", "RICE", null, today, today,
            0, [new(product.Id, 180, "HIGH")]), Token);
        await rules.SaveAsync(null, new("Starts tomorrow", "RICE", null, today.AddDays(15), today.AddDays(30),
            14, [new(product.Id, 500, "HIGH")]), Token);
        var seasonal = Assert.Single((await service.GetAsync("seasonal", new() { Search = "PLAN-A" }, Token)).Items);
        Assert.Equal(200, seasonal.TargetBaseQuantity);
        Assert.Equal(180, seasonal.SuggestedBaseQuantity);
        Assert.Equal(2, seasonal.Seasons.Count);
        Assert.Equal("HIGH", seasonal.Priority);
        Assert.Contains("SEASONAL", seasonal.ReasonCodes);
        Assert.Equal(200, (await service.PreviewAsync(product.Id, new(7, 10, 14), Token)).Item.TargetBaseQuantity);
        var seasonalFixedPreview = await service.PreviewAsync(product.Id,
            new(4, 10, 10, Method: "MIN_MAX", MinStockLevelBase: 30, TargetStockLevelBase: 80), Token);
        Assert.Equal(seasonal.TargetBaseQuantity, seasonalFixedPreview.Item.TargetBaseQuantity);
        Assert.Equal(seasonal.SuggestedBaseQuantity, seasonalFixedPreview.Item.SuggestedBaseQuantity);
        Assert.Contains("SEASONAL", seasonalFixedPreview.Item.ReasonCodes);
        Assert.Equal(row.Forecast.ToArray(), seasonal.Forecast.ToArray());
        Assert.Equal(row.EstimatedStockoutDate, seasonal.EstimatedStockoutDate);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE store_products SET minimum_order_quantity_base = {500L}, order_multiple_base = {100L} WHERE id = {product.Id}",
            Token);
        var demandSettings = await products.UpdateAsync(product.Id, new(null, 1,
            new(true, 80, 4, 10, 10, "DEMAND_BASED", FallbackMinStockLevelBase: 500)), Token);
        Assert.Equal("DEMAND_BASED", demandSettings.Replenishment!.Method);
        var demand = Assert.Single((await service.GetAsync("suggestions", new() { Search = "PLAN-A" }, Token)).Items);
        Assert.Equal("DEMAND_BASED", demand.Method);
        Assert.Equal(180, demand.SuggestedBaseQuantity);
        Assert.Contains("LEAD_TIME_RISK", demand.ReasonCodes);
        Assert.DoesNotContain("LOW_STOCK", demand.ReasonCodes);
        await products.UpdateAsync(product.Id, new(null, 30, new(true, 80, 4, 10, 10, "MIN_MAX")), Token);
        var prioritized = await service.GetAsync("suggestions", new() { Search = "PLAN-" }, Token);
        Assert.Equal([product.Id, otherSeasonalProduct.Id, emptyStoreProduct.Id], prioritized.Items.Select(item => item.StoreProductId));
        Assert.Contains("OUT_OF_STOCK", prioritized.Items[2].ReasonCodes);
        await rules.DeactivateAsync(overlapping.Id, Token);
        prioritized = await service.GetAsync("suggestions", new() { Search = "PLAN-" }, Token);
        Assert.Equal([otherSeasonalProduct.Id, product.Id, emptyStoreProduct.Id], prioritized.Items.Select(item => item.StoreProductId));
        await rules.SaveAsync(saved.Id, new("Prepare updated", "RICE", "Test", saved.StartsOn, saved.EndsOn,
            14, [new(product.Id)], Version: saved.Version), Token);
        var fallback = Assert.Single((await service.GetAsync("seasonal", new() { Search = "PLAN-A" }, Token)).Items);
        Assert.Equal(80, fallback.TargetBaseQuantity);
        Assert.Equal(60, fallback.SuggestedBaseQuantity);
        Assert.Equal("LOW", fallback.Priority);
        Assert.Contains("SEASONAL", fallback.ReasonCodes);
        await Assert.ThrowsAsync<ConflictException>(() => rules.SaveAsync(saved.Id,
            new("Stale", "RICE", null, saved.StartsOn, saved.EndsOn, 14, [new(product.Id, 500)], Version: saved.Version), Token));
        var list = await rules.ListAsync(new() { Search = "Prepare", PageSize = 1 }, Token);
        Assert.Equal(1, list.Summary.Active);
        await rules.DeactivateAsync(saved.Id, Token);
        Assert.Empty((await service.GetAsync("seasonal", new() { Search = "PLAN-A" }, Token)).Items);
        var reports = new InventoryPlanningReportService(planningData);
        var risk = await reports.ExpiryRiskAsync(new() { Search = "PLAN-A", WithinDays = 30 }, Token);
        Assert.Single(risk.Items);
        Assert.NotNull(risk.Items[0].AtRiskBaseQuantity);
        Assert.Equal(20, (await db.InventoryLots.Include(l => l.Balance).SingleAsync(l => l.Id == lot.Id, Token)).Balance.QuantityOnHand);
        Assert.Equal(4, await db.StockMovements.CountAsync(Token));
        Assert.Contains(await db.AuditLogs.ToListAsync(Token), a => a.Action == "SEASONAL_RULE_CREATED");
        var inventoryReports = new InventoryReportService(db, clock);
        var movement = await inventoryReports.GetMovementAsync(new() { FromDate = today.AddDays(-40), ToDate = today, Search = "PLAN-A" }, Token);
        Assert.Single(movement.Rows);
        Assert.Equal(20, movement.Rows[0].ClosingQuantity);

        var reversedSale = await db.StockMovements.SingleAsync(m => m.MovementNumber == "PLAN-SALE-10", Token);
        var reversalAt = BusinessCalendar.StartOfDay(today.AddDays(-5));
        var reversal = new StockMovement(store.Id, "PLAN-REVERSAL", StockMovementType.Reversal, reversalAt,
            user.Id, reversalOfMovementId: reversedSale.Id);
        reversal.AddItem(lot.Id, lot.ReceiveStock(50, 10));
        reversal.Post(user.Id, reversalAt);
        reversedSale.MarkReversed();
        db.StockMovements.Add(reversal);
        await db.SaveChangesAsync(Token);

        var seasonalSales = await planningData.SalesBetweenAsync(store.Id, [product.Id],
            BusinessCalendar.StartOfDay(today.AddDays(-40)), BusinessCalendar.StartOfDay(today), Token);
        Assert.Equal(100, Assert.Single(seasonalSales).NetQuantity);

        var packet = new Unit("PACK", "Gói");
        var carton = new Unit("CARTON", "Thùng");
        var pallet = new Unit("PALLET", "Kiện");
        var nested = new Product(category.Id, "PLAN-CARTON", "Carton planning");
        nested.AddPackaging(packet.Id, 1, true, false, true, "ACTIVE", "Gói 1 g");
        var nestedBox = nested.AddPackaging(box.Id, 20, false, true, true, "ACTIVE", "Hộp 20 gói");
        var nestedCarton = nested.AddPackaging(carton.Id, 200, false, true, false, "ACTIVE", "Thùng 10 hộp");
        nested.AddPackaging(pallet.Id, 2000, false, true, false, "INACTIVE", "Kiện 10 thùng");
        var nestedProduct = new StoreProduct(store.Id, nested.Id, minStockLevelBase: 100);
        nestedProduct.ConfigureReplenishment(true, 883, 10, 0, 14);
        var nestedLot = new InventoryLot(nestedProduct.Id, "CARTON-LOT", expiryDate: today.AddYears(1));
        var opening = new StockMovement(store.Id, "CARTON-IN", StockMovementType.StockIn, clock.UtcNow, user.Id);
        opening.AddItem(nestedLot.Id, nestedLot.ReceiveStock(13, 10));
        opening.Post(user.Id, clock.UtcNow);
        db.AddRange(packet, carton, pallet, nested, nestedProduct, nestedLot, opening);
        await db.SaveChangesAsync(Token);
        var cartonSuggestion = Assert.Single((await service.GetAsync("suggestions", new() { StoreProductId = nestedProduct.Id }, Token)).Items);
        Assert.Equal(nestedCarton.Id, cartonSuggestion.PurchasePackagingId);
        Assert.Equal("Thùng 10 hộp", cartonSuggestion.PurchaseUnit);
        Assert.Equal(200, cartonSuggestion.PurchaseConversionToBase);
        Assert.Equal(1000, cartonSuggestion.SuggestedBaseQuantity);
        Assert.Equal(5, cartonSuggestion.SuggestedPurchaseQuantity);
        Assert.Equal(2000, cartonSuggestion.EstimatedPurchaseUnitCost);
        var cartonPreview = await service.PreviewAsync(nestedProduct.Id,
            new(10, 0, 14, Method: "MIN_MAX", MinStockLevelBase: 100, TargetStockLevelBase: 883), Token);
        Assert.Equal(cartonSuggestion.PurchasePackagingId, cartonPreview.Item.PurchasePackagingId);
        Assert.Equal(cartonSuggestion.SuggestedBaseQuantity, cartonPreview.Item.SuggestedBaseQuantity);
        nestedCarton.UpdateDetails("Thùng 10 hộp", null, false, false);
        await db.SaveChangesAsync(Token);
        var boxFallback = Assert.Single((await service.GetAsync("suggestions", new() { StoreProductId = nestedProduct.Id }, Token)).Items);
        Assert.Equal(nestedBox.Id, boxFallback.PurchasePackagingId);
        Assert.Equal(880, boxFallback.SuggestedBaseQuantity);
        Assert.Equal(44, boxFallback.SuggestedPurchaseQuantity);
        Assert.Equal(13, nestedLot.Balance.QuantityOnHand);

        var lookupSupplier = new AgriSage.Domain.Features.Suppliers.Entities.Supplier(store.Id, "Pending supplier");
        product.UpdateSettings("LOCAL-LOOKUP", product.MinStockLevelBase);
        PurchasePlan LookupPlan(string number, long quantity = 40) {
            var plan = new PurchasePlan(store.Id, lookupSupplier.Id, user.Id, today.AddDays(10), number, null);
            plan.SetLine(product.Id, p.Packagings.Single(x => x.IsPurchaseUnit).Id, quantity, 12, 1000);
            return plan;
        }
        var incomingPlan = LookupPlan("KH-LOOKUP-OPEN");
        incomingPlan.Commit(clock.UtcNow); incomingPlan.Order(today.AddDays(10), clock.UtcNow);
        var completedPlan = LookupPlan("KH-LOOKUP-COMPLETED", 1);
        completedPlan.Commit(clock.UtcNow); completedPlan.Order(today.AddDays(10), clock.UtcNow);
        completedPlan.Receive(new Dictionary<Guid, long> { [product.Id] = 12 }, clock.UtcNow);
        var otherProductPending = LookupPlan("KH-LOOKUP-OTHER-PENDING", 1);
        otherProductPending.SetLine(nestedProduct.Id, nestedBox.Id, 1, 20, 1000);
        otherProductPending.Commit(clock.UtcNow); otherProductPending.Order(today.AddDays(10), clock.UtcNow);
        otherProductPending.Receive(new Dictionary<Guid, long> { [product.Id] = 12 }, clock.UtcNow);
        var cancelledPlan = LookupPlan("KH-LOOKUP-CANCELLED");
        cancelledPlan.Cancel(clock.UtcNow);
        var draftPlan = LookupPlan("KH-LOOKUP-DRAFT");
        db.AddRange(lookupSupplier, incomingPlan, completedPlan, otherProductPending, cancelledPlan, draftPlan);
        await db.SaveChangesAsync(Token);
        var lookup = new PurchasePlanService(db, new RowLockService(db), session.CurrentUser, clock,
            new AuditTrail(db, session.CurrentUser, clock), new ReadPermissions());
        foreach (var search in new[] { "LOCAL-LOOKUP", "PLAN-A", "Planning A" }) {
            var matches = await lookup.ListAsync(new() { Search = search }, Token);
            Assert.Equal(5, matches.TotalCount);
        }
        var pendingPlans = await lookup.ListAsync(new() { StoreProductId = product.Id, PendingOnly = true }, Token);
        Assert.Equal(incomingPlan.Id, Assert.Single(pendingPlans.Items).Id);
        Assert.Equal(1, pendingPlans.Summary.AwaitingReceipt);
        Assert.Equal(40_000m, pendingPlans.Summary.RemainingEstimatedTotal);
        var forecastPending = Assert.Single((await service.GetAsync("forecast", new() { StoreProductId = product.Id }, Token)).Items);
        Assert.Equal(480, forecastPending.PendingBaseQuantity);
        Assert.Equal(2, (await lookup.ListAsync(new() { PendingOnly = true }, Token)).TotalCount);
        Assert.Empty((await lookup.ListAsync(new() { StoreProductId = Guid.NewGuid(), PendingOnly = true }, Token)).Items);
        Assert.Equal(1, (await lookup.ListAsync(new() { Search = incomingPlan.PlanNumber }, Token)).TotalCount);
    }

    private sealed class ReadPermissions : IPermissionEvaluator
    {
        public Task<CurrentPermissionsResponse> CurrentAsync(CancellationToken token) =>
            Task.FromResult(new CurrentPermissionsResponse("STORE_OWNER", null, 0, null, []));
        public Task<bool> HasAsync(string code, CancellationToken token) => Task.FromResult(true);
    }
}
