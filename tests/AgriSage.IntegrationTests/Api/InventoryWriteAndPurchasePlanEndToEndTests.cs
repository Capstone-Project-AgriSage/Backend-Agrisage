using System.Net;
using System.Net.Http.Json;
using AgriSage.Application.Features.GoodsReceipts;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Permissions;
using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

public sealed class InventoryWriteAndPurchasePlanEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact]
    public async Task Existing_plans_receive_unique_numbers_and_a_revoked_sales_grant_is_preserved()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token, "20261203115919_GoodsReceiptApprovalWorkflow");
        using var scope = fixture.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var supplier = new AgriSage.Domain.Features.Suppliers.Entities.Supplier(fixture.StoreId, "Nhà cung cấp cũ");
        var role = new Role(RoleCode.SalesStaff, "Sales");
        var permission = PermissionCatalog.ByCode["REPLENISHMENT.READ"].Id;
        db.AddRange(supplier, role, new RolePermission(role.Id, permission, false));
        await db.SaveChangesAsync(token);
        var orderedId = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        var at = fixture.Clock.UtcNow;
        var expected = DateOnly.FromDateTime(at.UtcDateTime.AddHours(7)).AddDays(1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO purchase_plans (id, store_id, supplier_id, created_by, expected_on, status, ordered_at, created_at, updated_at)
            VALUES ({orderedId}, {fixture.StoreId}, {supplier.Id}, {fixture.User.UserId}, {expected}, 'ORDERED', {at}, {at}, {at}),
                   ({draftId}, {fixture.StoreId}, {supplier.Id}, {fixture.User.UserId}, {expected}, 'DRAFT', NULL, {at}, {at});
            """, token);

        await db.Database.MigrateAsync(token);
        var plans = await db.PurchasePlans.AsNoTracking().ToDictionaryAsync(plan => plan.Id, token);
        Assert.NotEqual(plans[orderedId].PlanNumber, plans[draftId].PlanNumber);
        Assert.Equal(at, plans[orderedId].CommittedAt);
        Assert.Equal("DRAFT", plans[draftId].Status);
        Assert.False(await db.RolePermissions.AsNoTracking().Where(grant => grant.RoleId == role.Id && grant.PermissionId == permission)
            .Select(grant => grant.IsGranted).SingleAsync(token));
    }

    [CreditDbFact]
    public async Task Staff_save_multiple_items_and_owner_commits_and_orders_without_stock_or_debt()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Nhân viên lập kế hoạch", token);
        var otherId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Nhân viên khác", token);
        using var owner = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        using var other = await host.ClientAsync(otherId, "SALES_STAFF", token);
        var supplier = await Supplier(owner, token);
        var expectedOn = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7)).AddDays(3);
        Guid secondProductId, secondPackagingId;
        using (var scope = fixture.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var category = await db.Products.Select(p => p.CategoryId).FirstAsync(token);
            var bottle = await db.Units.SingleAsync(u => u.Code == "BOTTLE", token);
            var second = new Product(category, "PLAN-SECOND", "Second product");
            secondPackagingId = second.AddPackaging(bottle.Id, 1, true, true, true, "ACTIVE").Id;
            var storeProduct = new StoreProduct(fixture.StoreId, second.Id);
            secondProductId = storeProduct.Id;
            db.AddRange(second, storeProduct);
            await db.SaveChangesAsync(token);
        }
        const string root = "/api/inventory/purchase-plans";
        var input = new PurchasePlanInput(supplier, expectedOn,
            [new(fixture.StoreProductId, fixture.PackagingId, 70, 85_000m), new(secondProductId, secondPackagingId, 150, 9_600m)],
            Guid.NewGuid(), "Giao nhiều đợt");
        using var directCommit = await staff.PostAsJsonAsync(root, input with { Commit = true }, token);
        Assert.Equal(HttpStatusCode.Forbidden, directCommit.StatusCode);
        var draft = await OkAsync(await staff.PostAsJsonAsync(root, input, token), token);
        Assert.Equal("DRAFT", draft.GetProperty("status").GetString());
        Assert.Equal(7_390_000m, draft.GetProperty("estimatedTotal").GetDecimal());
        var number = draft.GetProperty("planNumber").GetString()!;
        Assert.Matches("^KH-[0-9]{8}-[0-9]{4,}$", number);
        var route = root + "/" + Id(draft);
        using var staffCommit = await staff.PostAsync(route + "/commit", null, token);
        Assert.Equal(HttpStatusCode.Forbidden, staffCommit.StatusCode);
        using var staffOrder = await staff.PostAsJsonAsync(route + "/order", new PurchasePlanSchedule(expectedOn), token);
        Assert.Equal(HttpStatusCode.Forbidden, staffOrder.StatusCode);
        using var outOfOrder = await owner.PostAsJsonAsync(route + "/order", new PurchasePlanSchedule(expectedOn), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, outOfOrder.StatusCode);
        using var wrongEditor = await other.PutAsJsonAsync(route, input, token);
        Assert.Equal(HttpStatusCode.Forbidden, wrongEditor.StatusCode);
        var revised = await OkAsync(await staff.PutAsJsonAsync(route, input with { Note = "Giao hai đợt" }, token), token);
        Assert.Equal("Giao hai đợt", revised.GetProperty("note").GetString());
        var committed = await OkAsync(await owner.PostAsync(route + "/commit", null, token), token);
        Assert.Equal("COMMITTED", committed.GetProperty("status").GetString());
        var list = await OkAsync(await staff.GetAsync(root + $"?search={number}&supplierId={supplier}&status=COMMITTED", token), token);
        var listRow = list.GetProperty("items")[0];
        Assert.Equal(2, listRow.GetProperty("itemCount").GetInt32());
        Assert.Equal(7_390_000m, listRow.GetProperty("estimatedTotal").GetDecimal());
        Assert.Equal("Nhân viên lập kế hoạch", listRow.GetProperty("createdByName").GetString());
        Assert.Equal(1, list.GetProperty("summary").GetProperty("committed").GetInt32());
        Assert.Equal(7_390_000m, list.GetProperty("summary").GetProperty("remainingEstimatedTotal").GetDecimal());
        var ordered = await OkAsync(await owner.PostAsJsonAsync(route + "/order", new PurchasePlanSchedule(expectedOn), token), token);
        Assert.Equal("ORDERED", ordered.GetProperty("status").GetString());
        using var finalScope = fixture.Scope();
        var final = finalScope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.False(await final.StockMovements.AnyAsync(token));
        Assert.False(await final.DebtTransactions.AnyAsync(token));
        Assert.Equal(1000, await final.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));
    }

    [CreditDbFact]
    public async Task Concurrent_replays_return_one_sale_one_adjustment_and_one_receipt()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var client = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);

        var sale = new CounterSaleRequest("WALK_IN",
            [new(fixture.StoreProductId, fixture.PackagingId, 2, Lots: [new(fixture.LotId, 2)])],
            OperationKey: Guid.NewGuid());
        await CheckReplay("/api/counter-sales", sale, sale with { Note = "A different request" }, "order");
        var adjustment = new StockAdjustmentRequest("DAMAGED", "Test damage", [new(fixture.LotId, -3)], Guid.NewGuid());
        await CheckReplay("/api/inventory/adjustments", adjustment, adjustment with { Note = "Changed" });
        var supplier = await Supplier(client, token);
        var receipt = new CreateGoodsReceiptRequest(supplier, SupplierInvoiceNumber: "HD-01", OperationKey: Guid.NewGuid());
        await CheckReplay("/api/goods-receipts", receipt, receipt with { Note = "Changed" });
        using var duplicate = await client.PostAsJsonAsync("/api/goods-receipts",
            receipt with { SupplierInvoiceNumber = " hd-01 ", OperationKey = Guid.NewGuid() }, token);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        await OkAsync(await client.PostAsJsonAsync("/api/goods-receipts",
            receipt with { SupplierDeliveryReference = "DELIVERY-02", OperationKey = Guid.NewGuid() }, token), token);
        using var duplicateDelivery = await client.PostAsJsonAsync("/api/goods-receipts",
            receipt with { SupplierDeliveryReference = " delivery-02 ", OperationKey = Guid.NewGuid() }, token);
        Assert.Equal(HttpStatusCode.Conflict, duplicateDelivery.StatusCode);

        using var scope = fixture.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(1, await db.Orders.CountAsync(token));
        Assert.Equal(1, await db.Payments.CountAsync(token));
        Assert.Equal(2, await db.StockMovements.CountAsync(token));
        Assert.Equal(2, await db.GoodsReceipts.CountAsync(token));
        Assert.Equal(995, (await db.InventoryLotBalances.SingleAsync(b => b.InventoryLotId == fixture.LotId, token)).QuantityOnHand);

        async Task CheckReplay<T>(string route, T request, T different, string? resourceProperty = null)
        {
            var responses = await Task.WhenAll(client.PostAsJsonAsync(route, request, token),
                client.PostAsJsonAsync(route, request, token));
            using var firstResponse = responses[0];
            using var secondResponse = responses[1];
            var first = await OkAsync(firstResponse, token);
            var second = await OkAsync(secondResponse, token);
            if (resourceProperty is not null)
            {
                first = first.GetProperty(resourceProperty);
                second = second.GetProperty(resourceProperty);
            }
            Assert.Equal(Id(first), Id(second));
            using var conflict = await client.PostAsJsonAsync(route, different, token);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        }
    }

    [CreditDbFact]
    public async Task Ordered_plan_reduces_suggestion_and_only_confirmed_receipts_consume_its_quantity()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var client = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var supplier = await Supplier(client, token);
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        using (var scope = fixture.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var product = await db.StoreProducts.SingleAsync(p => p.Id == fixture.StoreProductId, token);
            product.UpdateSettings(null, 1200);
            product.ConfigureReplenishment(true, 1200, 7, 0, 7);
            await db.SaveChangesAsync(token);
        }

        const string plansRoute = "/api/inventory/purchase-plans";
        var input = new PurchasePlanInput(supplier, today.AddDays(2), [new(fixture.StoreProductId, fixture.PackagingId, 100, 1_000m)],
            Guid.NewGuid());
        var plan = await OkAsync(await client.PostAsJsonAsync(plansRoute, input, token), token);
        await OkAsync(await client.PostAsJsonAsync(plansRoute, input with
        {
            Lines = [input.Lines[0] with { EstimatedUnitCost = null }],
            OperationKey = Guid.NewGuid()
        }, token), token);
        var planId = Id(plan);
        Assert.Equal(planId, Id(await OkAsync(await client.PostAsJsonAsync(plansRoute, input, token), token)));
        var route = $"{plansRoute}/{planId}";
        Assert.Equal(200, (await Suggestion()).GetProperty("suggestedBaseQuantity").GetInt64());
        await OkAsync(await client.PostAsync(route + "/commit", null, token), token);
        Assert.Equal(100, (await Suggestion()).GetProperty("pendingBaseQuantity").GetInt64());
        await OkAsync(await client.PostAsJsonAsync(route + "/order", new PurchasePlanSchedule(input.ExpectedOn), token), token);
        var ordered = await Suggestion();
        Assert.Equal(100, ordered.GetProperty("incomingInTimeBaseQuantity").GetInt64());
        Assert.Equal(100, ordered.GetProperty("suggestedBaseQuantity").GetInt64());

        var receipt1 = await DraftExcel();
        Assert.Equal(100, (await Suggestion()).GetProperty("pendingBaseQuantity").GetInt64());
        await Submit(receipt1);
        var waiting = await OkAsync(await client.GetAsync(route, token), token);
        Assert.Equal(0, waiting.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
        Assert.Equal("PENDING_APPROVAL", waiting.GetProperty("receipts")[0].GetProperty("status").GetString());
        fixture.Clock.UtcNow = host.Clock.UtcNow;
        fixture.CommandHook.When = sql => sql.Contains("inventory_lot_balances", StringComparison.Ordinal);
        fixture.CommandHook.Then = async () =>
        {
            await OkAsync(await client.PostAsync(Confirm(receipt1), null, token), token);
        };
        using (var scope = fixture.Scope())
        {
            var report = await scope.ServiceProvider.GetRequiredService<IReplenishmentService>()
                .GetAsync("suggestions", new ReplenishmentRequest { StoreProductId = fixture.StoreProductId }, token);
            var consistent = Assert.Single(report.Items);
            Assert.Equal(1000, consistent.SellableBaseQuantity);
            Assert.Equal(100, consistent.PendingBaseQuantity);
            Assert.Equal(100, consistent.SuggestedBaseQuantity);
        }
        var partial = await OkAsync(await client.GetAsync(route, token), token);
        Assert.Equal("PARTIALLY_RECEIVED", partial.GetProperty("status").GetString());
        Assert.Equal(40, partial.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
        var plans = await OkAsync(await client.GetAsync(plansRoute, token), token);
        var summary = plans.GetProperty("summary");
        Assert.Equal(2, plans.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, summary.GetProperty("draftsMissingUnitCost").GetInt32());
        Assert.Equal(1, summary.GetProperty("awaitingReceipt").GetInt32());
        Assert.Equal(60_000m, summary.GetProperty("remainingEstimatedTotal").GetDecimal());
        Assert.Equal(60, (await Suggestion()).GetProperty("pendingBaseQuantity").GetInt64());
        Assert.Equal(100, (await Suggestion()).GetProperty("suggestedBaseQuantity").GetInt64());
        await OkAsync(await client.PostAsJsonAsync(route + "/order", new PurchasePlanSchedule(today.AddDays(20)), token), token);
        var delayed = await Suggestion();
        Assert.Equal(60, delayed.GetProperty("pendingBaseQuantity").GetInt64());
        Assert.Equal(0, delayed.GetProperty("incomingInTimeBaseQuantity").GetInt64());
        Assert.Equal(100, delayed.GetProperty("suggestedBaseQuantity").GetInt64());

        var receipt2 = await Draft("DO-02", 60);
        var competingReceipt = await Draft("DO-03", 60);
        await Submit(receipt2);
        await Submit(competingReceipt);
        var confirmations = await Task.WhenAll(client.PostAsync(Confirm(receipt2), null, token),
            client.PostAsync(Confirm(competingReceipt), null, token));
        Assert.Single(confirmations, result => result.IsSuccessStatusCode);
        Assert.Single(confirmations, result => result.StatusCode == HttpStatusCode.UnprocessableEntity);
        foreach (var response in confirmations) response.Dispose();
        var completed = await OkAsync(await client.GetAsync(route, token), token);
        Assert.Equal("COMPLETED", completed.GetProperty("status").GetString());
        Assert.Equal(100, completed.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
        var completedPlans = await OkAsync(await client.GetAsync(plansRoute, token), token);
        Assert.Equal(0m, completedPlans.GetProperty("summary").GetProperty("remainingEstimatedTotal").GetDecimal());
        Assert.Equal(0, (await Suggestion()).GetProperty("pendingBaseQuantity").GetInt64());
        using var finalScope = fixture.Scope();
        var final = finalScope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(2, await final.StockMovements.CountAsync(token));
        Assert.Equal(1100, await final.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));

        async Task<System.Text.Json.JsonElement> Suggestion()
        {
            var data = await OkAsync(await client.GetAsync(
                $"/api/inventory/replenishment/suggestions?storeProductId={fixture.StoreProductId}", token), token);
            return data.GetProperty("items")[0];
        }

        async Task<Guid> Draft(string reference, long quantity) => Id(await OkAsync(
            await client.PostAsJsonAsync("/api/goods-receipts", new CreateGoodsReceiptRequest(supplier,
                SupplierInvoiceNumber: "PLAN-INVOICE", SupplierDeliveryReference: reference, PurchasePlanId: planId,
                Items: [new(fixture.StoreProductId, fixture.PackagingId, quantity, 100, "PLAN-LOT", today, today.AddYears(1))]), token), token));

        async Task<Guid> DraftExcel()
        {
            var sheet = ReceiptToStocktakeEndToEndTests.Xlsx(
                ["SKU", "Bottle", 40, 100, "PLAN-LOT", today.AddYears(1), today]);
            using var form = ReceiptToStocktakeEndToEndTests.Form(supplier, sheet);
            form.Add(new StringContent(planId.ToString()), "purchasePlanId");
            form.Add(new StringContent("PLAN-INVOICE"), "supplierInvoiceNumber");
            form.Add(new StringContent("DO-01"), "supplierDeliveryReference");
            return Id(await OkAsync(await client.PostAsync("/api/goods-receipts/import", form, token), token));
        }

        static string Confirm(Guid id) => $"/api/goods-receipts/{id}/confirm";
        async Task Submit(Guid id) => await OkAsync(await client.PostAsync($"/api/goods-receipts/{id}/submit", null, token), token);
    }

    [CreditDbFact]
    public async Task Manual_receiving_rejects_manufacture_after_receipt_and_duplicate_lines()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var client = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var supplier = await Supplier(client, token);
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        var item = new GoodsReceiptItemRequest(fixture.StoreProductId, fixture.PackagingId, 1,
            1000, "TEST-LOT", today, today.AddYears(1));
        using var manufacture = await client.PostAsJsonAsync("/api/goods-receipts",
            new CreateGoodsReceiptRequest(supplier, host.Clock.UtcNow.AddDays(-1), Items: [item]), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, manufacture.StatusCode);
        using var duplicate = await client.PostAsJsonAsync("/api/goods-receipts",
            new CreateGoodsReceiptRequest(supplier, Items: [item, item]), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, duplicate.StatusCode);
    }

    private static async Task<Guid> Supplier(HttpClient client, CancellationToken token) => Id(await OkAsync(
        await client.PostAsJsonAsync("/api/suppliers", new { name = "Test supplier", code = "INV-SUP" }, token), token));

    private static Guid Id(System.Text.Json.JsonElement response) => response.GetProperty("id").GetGuid();
}
