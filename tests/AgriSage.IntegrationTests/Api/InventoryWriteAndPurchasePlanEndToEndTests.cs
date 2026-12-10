using System.Net;
using System.Net.Http.Json;
using AgriSage.Application.Features.GoodsReceipts;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Notifications;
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
        Assert.Equal(7_450_000m, draft.GetProperty("estimatedTotal").GetDecimal());
        Assert.Contains(draft.GetProperty("lines").EnumerateArray(), line =>
            line.GetProperty("storeProductId").GetGuid() == secondProductId &&
            line.GetProperty("estimatedUnitCost").GetDecimal() == 10_000m);
        var number = draft.GetProperty("planNumber").GetString()!;
        Assert.Matches("^KH-[0-9]{8}-[0-9]{4,}$", number);
        var route = root + "/" + Id(draft);
        using var draftOrder = await staff.GetAsync(route + "/order-excel", token);
        Assert.Equal(HttpStatusCode.Conflict, draftOrder.StatusCode);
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
        using var premature = await owner.PostAsync(route + "/commit", null, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, premature.StatusCode);
        var pending = await OkAsync(await staff.PostAsync(route + "/submit", null, token), token);
        Assert.Equal("PENDING_APPROVAL", pending.GetProperty("status").GetString());
        using var editPending = await staff.PutAsJsonAsync(route, input, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, editPending.StatusCode);
        var rejected = await OkAsync(await owner.PostAsJsonAsync(route + "/reject", new PurchasePlanDecision("Verify supplier terms"), token), token);
        Assert.Equal("REJECTED", rejected.GetProperty("status").GetString());
        await OkAsync(await staff.PutAsJsonAsync(route, input, token), token);
        await OkAsync(await staff.PostAsync(route + "/submit", null, token), token);
        var committed = await OkAsync(await owner.PostAsync(route + "/commit", null, token), token);
        Assert.Equal("COMMITTED", committed.GetProperty("status").GetString());
        using var approvedOrder = await staff.GetAsync(route + "/order-excel", token);
        Assert.Equal(HttpStatusCode.OK, approvedOrder.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", approvedOrder.Content.Headers.ContentType?.MediaType);
        using (var workbook = new ClosedXML.Excel.XLWorkbook(new MemoryStream(await approvedOrder.Content.ReadAsByteArrayAsync(token))))
        {
            var sheet = workbook.Worksheet("Nhập hàng");
            Assert.Equal(number, workbook.Worksheet("Thông tin đơn hàng").Cell("B3").GetString());
            Assert.Equal(7_450_000m, sheet.Cell("D6").GetValue<decimal>() * sheet.Cell("E6").GetValue<decimal>() + sheet.Cell("D7").GetValue<decimal>() * sheet.Cell("E7").GetValue<decimal>());
        }
        Assert.Equal(4, committed.GetProperty("approvalHistory").GetArrayLength());
        var list = await OkAsync(await staff.GetAsync(root + $"?search={number}&supplierId={supplier}&status=COMMITTED", token), token);
        var listRow = list.GetProperty("items")[0];
        Assert.Equal(2, listRow.GetProperty("itemCount").GetInt32());
        Assert.Equal(7_450_000m, listRow.GetProperty("estimatedTotal").GetDecimal());
        Assert.Equal("Nhân viên lập kế hoạch", listRow.GetProperty("createdByName").GetString());
        Assert.Equal(1, list.GetProperty("summary").GetProperty("committed").GetInt32());
        Assert.Equal(7_450_000m, list.GetProperty("summary").GetProperty("remainingEstimatedTotal").GetDecimal());
        var ordered = await OkAsync(await owner.PostAsJsonAsync(route + "/order", new PurchasePlanSchedule(expectedOn), token), token);
        Assert.Equal("ORDERED", ordered.GetProperty("status").GetString());
        using var blankCancellation = await owner.PostAsJsonAsync(route + "/cancel", new PurchasePlanDecision("   "), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blankCancellation.StatusCode);
        var cancelled = await OkAsync(await owner.PostAsJsonAsync(route + "/cancel", new PurchasePlanDecision("Nhà cung cấp ngừng giao hàng"), token), token);
        Assert.Equal("CANCELLED", cancelled.GetProperty("status").GetString());
        var cancellation = cancelled.GetProperty("approvalHistory").EnumerateArray()
            .Single(item => item.GetProperty("action").GetString() == "PURCHASE_PLAN_CANCELLED");
        Assert.Equal("Nhà cung cấp ngừng giao hàng", cancellation.GetProperty("reason").GetString());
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
        var pending = await CheckReplay("/api/inventory/adjustments", adjustment, adjustment with { Note = "Changed" });
        Assert.Equal("DRAFT", pending.GetProperty("status").GetString());
        using (var pendingScope = fixture.Scope())
        {
            var pendingDb = pendingScope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            Assert.Equal(998, (await pendingDb.InventoryLotBalances.SingleAsync(b => b.InventoryLotId == fixture.LotId, token)).QuantityOnHand);
        }
        var approvals = await Task.WhenAll(
            client.PostAsJsonAsync($"/api/inventory/adjustments/{Id(pending)}/approve", new StockAdjustmentDecision("Verified damage"), token),
            client.PostAsJsonAsync($"/api/inventory/adjustments/{Id(pending)}/approve", new StockAdjustmentDecision("Verified damage"), token));
        foreach (var response in approvals)
        {
            using (response) Assert.Equal("APPROVED", (await OkAsync(response, token)).GetProperty("status").GetString());
        }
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

        async Task<System.Text.Json.JsonElement> CheckReplay<T>(string route, T request, T different, string? resourceProperty = null)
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
            return first;
        }
    }

    [CreditDbFact]
    public async Task Ordered_plan_reduces_suggestion_and_only_confirmed_receipts_consume_its_quantity()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var client = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Receiving staff", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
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
        var waiting = await OkAsync(await client.GetAsync(route, token), token);
        Assert.Equal(0, waiting.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
        Assert.Equal("DRAFT", waiting.GetProperty("receipts")[0].GetProperty("status").GetString());
        fixture.Clock.UtcNow = host.Clock.UtcNow;
        fixture.CommandHook.When = sql => sql.Contains("inventory_lot_balances", StringComparison.Ordinal);
        fixture.CommandHook.Then = async () =>
        {
            Assert.Equal("CONFIRMED", (await Submit(receipt1)).GetProperty("status").GetString());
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
        var emptyDraft = await OkAsync(await staff.PostAsJsonAsync("/api/goods-receipts",
            new CreateGoodsReceiptRequest(supplier, PurchasePlanId: planId), token), token);
        Assert.Empty(emptyDraft.GetProperty("items").EnumerateArray());
        var suggestion = Assert.Single(emptyDraft.GetProperty("plannedItems").EnumerateArray());
        Assert.Equal(fixture.StoreProductId, suggestion.GetProperty("storeProductId").GetGuid());
        Assert.Equal(fixture.PackagingId, suggestion.GetProperty("productPackagingId").GetGuid());
        Assert.Equal(60, suggestion.GetProperty("suggestedPurchaseQuantity").GetInt64());
        Assert.Equal(1_000m, suggestion.GetProperty("estimatedUnitCost").GetDecimal());
        Assert.Equal("CONFIRMED", partial.GetProperty("receipts")[0].GetProperty("status").GetString());
        Assert.Equal(40, partial.GetProperty("receipts")[0].GetProperty("lines")[0].GetProperty("baseQuantity").GetInt64());
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, partial.GetProperty("receipts")[0].GetProperty("confirmedAt").ValueKind);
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
        var submissions = await Task.WhenAll(Submit(receipt2), Submit(competingReceipt));
        Assert.Single(submissions, result => result.GetProperty("status").GetString() == "CONFIRMED");
        var exception = Assert.Single(submissions, result => result.GetProperty("status").GetString() == "PENDING_APPROVAL");
        Assert.Equal("QUANTITY_OVER_PLAN", exception.GetProperty("approvalHistory")[0].GetProperty("reason").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsync(Confirm(Id(exception)), null, token)).StatusCode);
        var approved = await OkAsync(await client.PostAsync(Confirm(Id(exception)), null, token), token);
        Assert.Equal("CONFIRMED", approved.GetProperty("status").GetString());
        await OkAsync(await client.PostAsync(Confirm(Id(exception)), null, token), token);
        var completed = await OkAsync(await client.GetAsync(route, token), token);
        Assert.Equal("COMPLETED", completed.GetProperty("status").GetString());
        Assert.Equal(160, completed.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
        Assert.Equal(0, completed.GetProperty("lines")[0].GetProperty("remainingBaseQuantity").GetInt64());
        Assert.Equal(100m, completed.GetProperty("progressPercent").GetDecimal());
        using var afterCompletion = await staff.PostAsJsonAsync("/api/goods-receipts",
            new CreateGoodsReceiptRequest(supplier, PurchasePlanId: planId), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, afterCompletion.StatusCode);
        var completedPlans = await OkAsync(await client.GetAsync(plansRoute, token), token);
        Assert.Equal(0m, completedPlans.GetProperty("summary").GetProperty("remainingEstimatedTotal").GetDecimal());
        Assert.Equal(0, (await Suggestion()).GetProperty("pendingBaseQuantity").GetInt64());
        using var finalScope = fixture.Scope();
        var final = finalScope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(3, await final.StockMovements.CountAsync(token));
        Assert.Equal(1160, await final.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));

        async Task<System.Text.Json.JsonElement> Suggestion()
        {
            var data = await OkAsync(await client.GetAsync(
                $"/api/inventory/replenishment/suggestions?storeProductId={fixture.StoreProductId}", token), token);
            return data.GetProperty("items")[0];
        }

        async Task<Guid> Draft(string reference, long quantity) => Id(await OkAsync(
            await staff.PostAsJsonAsync("/api/goods-receipts", new CreateGoodsReceiptRequest(supplier,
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
            return Id(await OkAsync(await staff.PostAsync("/api/goods-receipts/import", form, token), token));
        }

        static string Confirm(Guid id) => $"/api/goods-receipts/{id}/confirm";
        async Task<System.Text.Json.JsonElement> Submit(Guid id) => await OkAsync(await staff.PostAsync($"/api/goods-receipts/{id}/submit", null, token), token);
    }

    [CreditDbFact]
    public async Task Price_and_off_plan_items_require_review_and_owner_can_close_short()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var owner = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Receiving staff", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        var supplier = await Supplier(owner, token);
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        Guid offPlanProduct, offPlanPackaging;
        using (var scope = fixture.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var category = await db.Products.Select(p => p.CategoryId).FirstAsync(token);
            var unit = await db.Units.SingleAsync(u => u.Code == "BOTTLE", token);
            var product = new Product(category, "OFF-PLAN", "Off-plan product");
            offPlanPackaging = product.AddPackaging(unit.Id, 1, true, true, true, "ACTIVE").Id;
            var storeProduct = new StoreProduct(fixture.StoreId, product.Id);
            offPlanProduct = storeProduct.Id;
            db.AddRange(product, storeProduct);
            await db.SaveChangesAsync(token);
        }

        const string plans = "/api/inventory/purchase-plans";
        const string receipts = "/api/goods-receipts";
        var input = new PurchasePlanInput(supplier, today, [new(fixture.StoreProductId, fixture.PackagingId, 10, 100)], Commit: true);
        var plan = await OkAsync(await owner.PostAsJsonAsync(plans, input, token), token);
        var planId = Id(plan);
        var planUrl = plans + "/" + planId;
        using var beforeOrder = await staff.PostAsJsonAsync(receipts, new CreateGoodsReceiptRequest(supplier, PurchasePlanId: planId), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, beforeOrder.StatusCode);
        await OkAsync(await owner.PostAsJsonAsync(planUrl + "/order", new PurchasePlanSchedule(today), token), token);

        var line = new GoodsReceiptItemRequest(fixture.StoreProductId, fixture.PackagingId, 3, 1_001, "EXCEPTION", ExpiryDate: today.AddYears(1));
        var linked = new CreateGoodsReceiptRequest(supplier, PurchasePlanId: planId, Items:
            [line, new(offPlanProduct, offPlanPackaging, 1, 20, "OFF-PLAN-LOT", ExpiryDate: today.AddYears(1))]);
        var draft = await OkAsync(await staff.PostAsJsonAsync(receipts, linked, token), token);
        var receiptUrl = receipts + "/" + Id(draft);
        var pending = await OkAsync(await staff.PostAsync(receiptUrl + "/submit", null, token), token);
        Assert.Equal("PENDING_APPROVAL", pending.GetProperty("status").GetString());
        var reasons = pending.GetProperty("approvalHistory")[0].GetProperty("reason").GetString()!.Split(',');
        Assert.Contains("UNPLANNED_PRODUCT", reasons);
        Assert.Contains("COST_OVER_PLAN", reasons);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, pending.GetProperty("stockMovementId").ValueKind);
        using var beforeReview = await owner.PostAsJsonAsync(planUrl + "/close-short", new PurchasePlanDecision("Supplier sold out"), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, beforeReview.StatusCode);
        await OkAsync(await owner.PostAsync(receiptUrl + "/confirm", null, token), token);
        var closed = await OkAsync(await owner.PostAsJsonAsync(planUrl + "/close-short", new PurchasePlanDecision("Supplier sold out"), token), token);
        Assert.Equal("CLOSED_SHORT", closed.GetProperty("status").GetString());
        Assert.Equal(3, closed.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
        Assert.Equal(7, closed.GetProperty("lines")[0].GetProperty("remainingBaseQuantity").GetInt64());
        Assert.Equal("Supplier sold out", closed.GetProperty("approvalHistory").EnumerateArray().Last().GetProperty("reason").GetString());
        using var afterClose = await staff.PostAsJsonAsync(receipts, linked, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, afterClose.StatusCode);

        var unplanned = linked with { PurchasePlanId = null, Items = [line] };
        var staffReceipt = await OkAsync(await staff.PostAsJsonAsync(receipts, unplanned, token), token);
        var staffReceiptUrl = receipts + "/" + Id(staffReceipt);
        await OkAsync(await owner.PutAsJsonAsync(staffReceiptUrl,
            new UpdateGoodsReceiptRequest(supplier, host.Clock.UtcNow.AddMinutes(-1)), token), token);
        var ownerSubmission = await OkAsync(await owner.PostAsync(staffReceiptUrl + "/submit", null, token), token);
        Assert.Equal("PENDING_APPROVAL", ownerSubmission.GetProperty("status").GetString());
        var ownerReceipt = await OkAsync(await owner.PostAsJsonAsync(receipts, unplanned, token), token);
        var direct = await OkAsync(await owner.PostAsync(receipts + "/" + Id(ownerReceipt) + "/submit", null, token), token);
        Assert.Equal("CONFIRMED", direct.GetProperty("status").GetString());

        List<Guid> outbox;
        using (var scope = host.App.Services.CreateScope())
            outbox = await scope.ServiceProvider.GetRequiredService<NotificationDispatcher>().DueAsync(100, token);
        foreach (var id in outbox)
        {
            using var scope = host.App.Services.CreateScope();
            var dispatcher = scope.ServiceProvider.GetRequiredService<NotificationDispatcher>();
            await dispatcher.DispatchAsync(id, token);
            await dispatcher.DispatchAsync(id, token);
        }

        using var verification = fixture.Scope();
        var notifications = await verification.ServiceProvider.GetRequiredService<AgriSageDbContext>().Notifications
            .Where(notification => notification.NotificationType == "PURCHASE_REVIEW").ToListAsync(token);
        Assert.Equal(2, notifications.Count(n => n.UserId == fixture.User.UserId));
        Assert.Equal(1, notifications.Count(n => n.UserId == staffId));
    }

    [CreditDbFact]
    public async Task Planned_excel_template_imports_multiple_lots_and_distinguishes_exceptions_from_errors()
    {
        var token = TestContext.Current.CancellationToken;
        var importKey = Guid.NewGuid();
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var owner = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Excel receiving staff", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        var supplier = await Supplier(owner, token);
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        const string receipts = "/api/goods-receipts";
        const string plans = "/api/inventory/purchase-plans";
        var request = new PurchasePlanInput(supplier, today,
            [new(fixture.StoreProductId, fixture.PackagingId, 10, 100)], Commit: true);
        var plan = await OkAsync(await owner.PostAsJsonAsync(plans, request, token), token);
        var planId = Id(plan);
        await OkAsync(await owner.PostAsJsonAsync(plans + "/" + planId + "/order", new PurchasePlanSchedule(today), token), token);
        using var template = await staff.GetAsync(plans + "/" + planId + "/order-excel", token);
        Assert.True(template.IsSuccessStatusCode);
        using var file = await template.Content.ReadAsStreamAsync(token);
        using var workbook = new ClosedXML.Excel.XLWorkbook(file);
        var sheet = workbook.Worksheet("Nhập hàng");
        Assert.Equal("SKU", sheet.Cell("A6").GetString());
        Assert.Equal(10, sheet.Cell("D6").GetValue<int>());
        Assert.Equal(0, sheet.Cell("F6").GetValue<int>());
        Assert.Equal(10, sheet.Cell("G6").GetValue<int>());
        Assert.True(sheet.Cell("A6").Style.Protection.Locked);
        Assert.False(sheet.Cell("H6").Style.Protection.Locked);
        Assert.True(sheet.Protection.IsProtected);

        sheet.Cell("A7").Value = "SKU";
        sheet.Cell("C7").Value = "Bottle";
        sheet.Cell("D7").Value = 10; // Another prefilled line with no actual data is skipped.
        sheet.Cell("A8").Value = "SKU";
        sheet.Cell("C8").Value = "Bottle";
        Fill(6, 6, 1_000, "FIRST");
        Fill(8, 5, 1_250, "SECOND");
        var header = workbook.Worksheet("Thông tin đơn hàng");
        header.Cell(10, 2).Value = today.ToString("yyyy-MM-dd");
        header.Cell(11, 2).Value = "00:00";
        header.Cell(12, 2).Value = "0000123";
        header.Cell(13, 2).Value = today.ToString("dd/MM/yyyy");
        header.Cell(14, 2).Value = "0000456";
        header.Cell(15, 2).Value = "Giao hai lô";
        using var filled = new MemoryStream();
        workbook.SaveAs(filled);
        var filledBytes = filled.ToArray();

        using var badFileResponse = await staff.PostAsync(receipts + "/import", Form(invalid: true), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badFileResponse.StatusCode);
        var preview = await OkAsync(await staff.PostAsync(receipts + "/import/preview", Form(invalid: false), token), token);
        Assert.Equal(2, preview.GetProperty("validRowCount").GetInt32());
        Assert.Equal(planId, preview.GetProperty("header").GetProperty("purchasePlanId").GetGuid());
        Assert.Equal(supplier, preview.GetProperty("header").GetProperty("supplierId").GetGuid());
        Assert.Equal("0000123", preview.GetProperty("header").GetProperty("supplierInvoiceNumber").GetString());
        Assert.Equal("0000456", preview.GetProperty("header").GetProperty("supplierDeliveryReference").GetString());
        using (var mismatch = Form(invalid: false))
        {
            mismatch.Add(new StringContent(Guid.NewGuid().ToString()), "purchasePlanId");
            using var rejected = await staff.PostAsync(receipts + "/import/preview", mismatch, token);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        var first = preview.GetProperty("rows")[0];
        var second = preview.GetProperty("rows")[1];
        Assert.Equal(6, first.GetProperty("rowNumber").GetInt32());
        Assert.Equal(8, second.GetProperty("rowNumber").GetInt32());
        Assert.Contains(first.GetProperty("approvalReasons").EnumerateArray(), reason => reason.GetString() == "QUANTITY_OVER_PLAN");
        Assert.Contains(second.GetProperty("approvalReasons").EnumerateArray(), reason => reason.GetString() == "COST_OVER_PLAN");
        var draft = await OkAsync(await staff.PostAsync(receipts + "/import", Form(invalid: false), token), token);
        Assert.Equal("DRAFT", draft.GetProperty("status").GetString());
        Assert.Equal(TimeSpan.Zero, draft.GetProperty("receivedAt").GetDateTimeOffset().Offset);
        Assert.Equal(2, draft.GetProperty("items").GetArrayLength());
        var retry = await OkAsync(await staff.PostAsync(receipts + "/import", Form(invalid: false), token), token);
        Assert.Equal(Id(draft), Id(retry));
        var pending = await OkAsync(await staff.PostAsync(receipts + "/" + Id(draft) + "/submit", null, token), token);
        Assert.Equal("PENDING_APPROVAL", pending.GetProperty("status").GetString());
        var confirmed = await OkAsync(await owner.PostAsync(receipts + "/" + Id(draft) + "/confirm", null, token), token);
        Assert.Equal("CONFIRMED", confirmed.GetProperty("status").GetString());

        void Fill(int row, int quantity, int cost, string lot)
        {
            sheet.Cell(row, 8).Value = quantity;
            sheet.Cell(row, 9).Value = cost;
            sheet.Cell(row, 10).Value = lot;
            sheet.Cell(row, 12).Value = today.AddYears(1).ToDateTime(TimeOnly.MinValue);
        }

        MultipartFormDataContent Form(bool invalid)
        {
            var bytes = filledBytes;
            if (invalid)
            {
                using var input = new MemoryStream(filledBytes);
                using var invalidBook = new ClosedXML.Excel.XLWorkbook(input);
                invalidBook.Worksheet("Nhập hàng").Cell("H8").Value = -1;
                using var output = new MemoryStream();
                invalidBook.SaveAs(output);
                bytes = output.ToArray();
            }
            var form = new MultipartFormDataContent();
            form.Add(new StringContent(importKey.ToString()), "idempotencyKey");
            form.Add(new StringContent("true"), "confirmNewDelivery");
            form.Add(new StringContent("Confirmed separate test delivery"), "newDeliveryReason");
            form.Add(new ByteArrayContent(bytes), "file", "DonDatHang.xlsx");
            return form;
        }
    }

    [CreditDbFact]
    public async Task Unplanned_workbook_delivery_header_imports_with_vietnam_time_and_retries_once()
    {
        var token = TestContext.Current.CancellationToken;
        var importKey = Guid.NewGuid();
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var owner = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var supplier = await Supplier(owner, token);
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        using var download = await owner.GetAsync("/api/goods-receipts/import-template?supplierId=" + supplier, token);
        Assert.True(download.IsSuccessStatusCode);
        using var workbook = new ClosedXML.Excel.XLWorkbook(await download.Content.ReadAsStreamAsync(token));
        var header = workbook.Worksheet("Thông tin đơn hàng");
        header.Cell("B10").Value = today.ToString("dd/MM/yyyy"); header.Cell("B11").Value = "00:00";
        header.Cell("B12").Value = "000123"; header.Cell("B13").Value = today.ToString("yyyy-MM-dd");
        header.Cell("B14").Value = "000456";
        var sheet = workbook.Worksheet("Nhập hàng");
        sheet.Cell("A6").Value = "SKU"; sheet.Cell("C6").Value = "Bottle";
        sheet.Cell("H6").Value = 2; sheet.Cell("I6").Value = 80000;
        sheet.Cell("J6").Value = "000001"; sheet.Cell("L6").Value = today.AddYears(1).ToDateTime(TimeOnly.MinValue);
        using var filled = new MemoryStream(); workbook.SaveAs(filled); var bytes = filled.ToArray();
        var preview = await OkAsync(await owner.PostAsync("/api/goods-receipts/import/preview", Form(), token), token);
        Assert.Equal(1, preview.GetProperty("validRowCount").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, preview.GetProperty("header").GetProperty("purchasePlanId").ValueKind);
        var imported = await OkAsync(await owner.PostAsync("/api/goods-receipts/import", Form(), token), token);
        Assert.Equal("DRAFT", imported.GetProperty("status").GetString());
        Assert.Equal(160000m, imported.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(TimeSpan.Zero, imported.GetProperty("receivedAt").GetDateTimeOffset().Offset);
        var retry = await OkAsync(await owner.PostAsync("/api/goods-receipts/import", Form(), token), token);
        Assert.Equal(Id(imported), Id(retry));
        MultipartFormDataContent Form()
        {
            var form = new MultipartFormDataContent();
            form.Add(new StringContent(importKey.ToString()), "idempotencyKey");
            form.Add(new StringContent("true"), "confirmNewDelivery");
            form.Add(new StringContent("Confirmed separate test delivery"), "newDeliveryReason");
            form.Add(new ByteArrayContent(bytes), "file", "NhapDotXuat.xlsx"); return form;
        }
    }

    [CreditDbFact]
    public async Task Reused_order_workbook_checks_database_progress_and_document_identity_across_deliveries()
    {
        var token = TestContext.Current.CancellationToken;
        var importKey = Guid.NewGuid();
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var owner = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Multi delivery staff", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        using (var scope = fixture.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
            var packaging = await db.ProductPackagings.SingleAsync(p => p.Id == fixture.PackagingId, token);
            packaging.UpdateDetails("Bottle 100 ml", packaging.Barcode, true, true);
            await db.SaveChangesAsync(token);
        }
        var supplier = await Supplier(owner, token);
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        const string plans = "/api/inventory/purchase-plans";
        const string receipts = "/api/goods-receipts";
        var plan = await OkAsync(await owner.PostAsJsonAsync(plans, new PurchasePlanInput(supplier, today,
            [new(fixture.StoreProductId, fixture.PackagingId, 10, 100)], Commit: true), token), token);
        var planId = Id(plan);
        await OkAsync(await owner.PostAsync(plans + "/" + planId + "/order", JsonContent.Create(new PurchasePlanSchedule(today)), token), token);
        var original = await (await staff.GetAsync(plans + "/" + planId + "/order-excel", token)).Content.ReadAsByteArrayAsync(token);
        var firstBytes = Delivery("DO-1", 2, 2, tamper: false);
        var preview = await OkAsync(await staff.PostAsync(receipts + "/import/preview", Form(firstBytes), token), token);
        Assert.Equal(2, preview.GetProperty("validRowCount").GetInt32());
        Assert.Equal(400m, preview.GetProperty("subtotalAmount").GetDecimal());
        var first = await OkAsync(await staff.PostAsync(receipts + "/import", Form(firstBytes), token), token);
        var firstId = Id(first);
        Assert.Equal(TimeSpan.Zero, first.GetProperty("receivedAt").GetDateTimeOffset().Offset);
        Assert.Equal(firstId, Id(await OkAsync(await staff.PostAsync(receipts + "/import", Form(firstBytes), token), token)));
        var submitted = await OkAsync(await staff.PostAsync(receipts + "/" + firstId + "/submit", null, token), token);
        if (submitted.GetProperty("status").GetString() == "PENDING_APPROVAL")
            await OkAsync(await owner.PostAsync(receipts + "/" + firstId + "/confirm", null, token), token);
        var afterFirst = await OkAsync(await owner.GetAsync(plans + "/" + planId, token), token);
        Assert.Equal(4, afterFirst.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
        using var duplicate = await staff.PostAsync(receipts + "/import", Form(Delivery("DO-1", 3, 2, tamper: false), Guid.NewGuid()), token);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using var changedInvoice = await staff.PostAsync(receipts + "/import", Form(Delivery("DO-1", 2, 2, tamper: false, invoice: "OTHER-INVOICE"), Guid.NewGuid()), token);
        Assert.Equal(HttpStatusCode.Conflict, changedInvoice.StatusCode);

        // Reuse the original file: its reference figures are stale and deliberately forged.
        var secondBytes = Delivery("DO-2", 2, 5, tamper: true);
        importKey = Guid.NewGuid();
        var secondPreview = await OkAsync(await staff.PostAsync(receipts + "/import/preview", Form(secondBytes), token), token);
        Assert.Equal(700m, secondPreview.GetProperty("subtotalAmount").GetDecimal());
        Assert.Contains(secondPreview.GetProperty("rows")[0].GetProperty("approvalReasons").EnumerateArray(), reason => reason.GetString() == "QUANTITY_OVER_PLAN");
        Assert.DoesNotContain(secondPreview.GetProperty("rows")[0].GetProperty("approvalReasons").EnumerateArray(), reason => reason.GetString() == "COST_OVER_PLAN");
        var second = await OkAsync(await staff.PostAsync(receipts + "/import", Form(secondBytes), token), token);
        var secondId = Id(second);
        Assert.NotEqual(firstId, secondId);
        Assert.Equal("PENDING_APPROVAL", (await OkAsync(await staff.PostAsync(receipts + "/" + secondId + "/submit", null, token), token)).GetProperty("status").GetString());
        await OkAsync(await owner.PostAsync(receipts + "/" + secondId + "/confirm", null, token), token);
        var afterSecond = await OkAsync(await owner.GetAsync(plans + "/" + planId, token), token);
        Assert.Equal(11, afterSecond.GetProperty("lines")[0].GetProperty("receivedBaseQuantity").GetInt64());
        Assert.Equal(secondId, Id(await OkAsync(await staff.PostAsync(receipts + "/import", Form(secondBytes), token), token)));
        using var closed = await staff.PostAsync(receipts + "/import/preview", Form(Delivery("DO-3", 1, 1, tamper: false)), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, closed.StatusCode);

        byte[] Delivery(string reference, int a, int b, bool tamper, string invoice = "SAME-INVOICE")
        {
            using var workbook = new ClosedXML.Excel.XLWorkbook(new MemoryStream(original));
            var sheet = workbook.Worksheet("Nhập hàng");
            Assert.Equal("Bottle 100 ml", sheet.Cell("C6").GetString());
            sheet.Cell("A7").Value = "SKU"; sheet.Cell("C7").Value = "Bottle 100 ml";
            foreach (var (row, qty) in new[] { (6, a), (7, b) })
            {
                sheet.Cell(row, 8).Value = qty; sheet.Cell(row, 9).Value = 100;
                sheet.Cell(row, 10).Value = reference + "-LOT-" + row;
                sheet.Cell(row, 11).Value = today.ToDateTime(TimeOnly.MinValue);
                sheet.Cell(row, 12).Value = today.AddYears(1).ToDateTime(TimeOnly.MinValue);
                if (tamper)
                {
                    sheet.Cell(row, 2).Value = "Forged product name";
                    sheet.Cell(row, 4).Value = 9999; sheet.Cell(row, 5).Value = 9999;
                    sheet.Cell(row, 6).Value = 0; sheet.Cell(row, 7).Value = 9999;
                    sheet.Cell(row, 13).Value = 1;
                }
            }
            var header = workbook.Worksheet("Thông tin đơn hàng");
            header.Cell("B10").Value = today.ToString("dd/MM/yyyy"); header.Cell("B11").Value = "00:00";
            header.Cell("B12").Value = invoice; header.Cell("B13").Value = today.ToString("yyyy-MM-dd");
            header.Cell("B14").Value = reference;
            using var stream = new MemoryStream(); workbook.SaveAs(stream); return stream.ToArray();
        }
        MultipartFormDataContent Form(byte[] bytes, Guid? sessionKey = null)
        {
            var form = new MultipartFormDataContent();
            form.Add(new StringContent((sessionKey ?? importKey).ToString()), "idempotencyKey");
            form.Add(new StringContent("true"), "confirmNewDelivery");
            form.Add(new StringContent("Confirmed separate test delivery"), "newDeliveryReason");
            form.Add(new ByteArrayContent(bytes), "file", "DonDatHang.xlsx"); return form;
        }
    }

    [CreditDbFact]
    public async Task Quality_excel_records_two_lots_posts_only_95_accepted_and_keeps_5_pending()
    {
        var token = TestContext.Current.CancellationToken;
        var importKey = Guid.NewGuid();
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var owner = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var supplier = await Supplier(owner, token);
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        const string plans = "/api/inventory/purchase-plans";
        const string receipts = "/api/goods-receipts";
        var plan = await OkAsync(await owner.PostAsJsonAsync(plans,
            new PurchasePlanInput(supplier, today, [new(fixture.StoreProductId, fixture.PackagingId, 100, 100)], Commit: true), token), token);
        await OkAsync(await owner.PostAsJsonAsync(plans + "/" + Id(plan) + "/order", new PurchasePlanSchedule(today), token), token);
        var bytes = await owner.GetByteArrayAsync(plans + "/" + Id(plan) + "/order-excel", token);
        using var book = new ClosedXML.Excel.XLWorkbook(new MemoryStream(bytes));
        var sheet = book.Worksheet("Nhập hàng");
        for (var row = 6; row <= 7; row++)
        {
            sheet.Cell(row, 1).Value = "SKU"; sheet.Cell(row, 3).Value = "Bottle";
            sheet.Cell(row, 8).Value = row == 6 ? 60 : 40;
            sheet.Cell(row, 9).Value = 100; sheet.Cell(row, 10).Value = row == 6 ? "QUALITY-A" : "QUALITY-B";
            sheet.Cell(row, 12).Value = today.AddYears(row == 6 ? 1 : 2).ToDateTime(TimeOnly.MinValue);
            sheet.Cell(row, 14).Value = row == 6 ? 2 : 3;
            sheet.Cell(row, 15).Value = "Damaged bags, pending handling";
        }
        var header = book.Worksheet("Thông tin đơn hàng");
        header.Cell("B10").Value = today.ToString("yyyy-MM-dd"); header.Cell("B11").Value = "00:00";
        header.Cell("B12").Value = "QUALITY-INVOICE"; header.Cell("B14").Value = "QUALITY-DELIVERY";
        using var exportStream = new MemoryStream();
        var preview = await OkAsync(await owner.PostAsync(receipts + "/import/preview", Form(), token), token);
        Assert.Equal(9500m, preview.GetProperty("subtotalAmount").GetDecimal());
        Assert.Equal(58, preview.GetProperty("rows")[0].GetProperty("acceptedQuantity").GetInt64());
        Assert.Equal(3, preview.GetProperty("rows")[1].GetProperty("rejectedQuantity").GetInt64());
        sheet.Cell("N6").Value = 61;
        var invalid = await OkAsync(await owner.PostAsync(receipts + "/import/preview", Form(), token), token);
        Assert.Equal(1, invalid.GetProperty("validRowCount").GetInt32());
        using var blocked = await owner.PostAsync(receipts + "/import", Form(), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
        sheet.Cell("N6").Value = 2;
        var draft = await OkAsync(await owner.PostAsync(receipts + "/import", Form(), token), token);
        var confirmed = await OkAsync(await owner.PostAsync(receipts + "/" + Id(draft) + "/submit", null, token), token);
        Assert.Equal("CONFIRMED", confirmed.GetProperty("status").GetString());
        Assert.Equal(9500m, confirmed.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(5, confirmed.GetProperty("items").EnumerateArray().Sum(item => item.GetProperty("rejectedQuantity").GetInt64()));
        using var scope = fixture.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(1095, await db.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));
        var movementItems = await db.StockMovementItems.Where(item => item.GoodsReceiptItemId != null).ToListAsync(token);
        Assert.Equal(95, movementItems.Sum(item => item.QuantityDeltaBase));
        Assert.Equal(2, movementItems.Count);
        var progress = await OkAsync(await owner.GetAsync(plans + "/" + Id(plan), token), token);
        Assert.Equal("PARTIALLY_RECEIVED", progress.GetProperty("status").GetString());
        Assert.Equal(5, progress.GetProperty("lines")[0].GetProperty("remainingBaseQuantity").GetInt64());

        var rejectedItem = confirmed.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("supplierLotNumber").GetString() == "QUALITY-A");
        var handlingPath = receipts + "/" + Id(draft) + "/rejected-returns";
        var returnRequest = new RejectedGoodsReturnRequest("Return damaged bags", Guid.NewGuid(), "RETURN", [new(Id(rejectedItem), 1)]);
        var handled = await OkAsync(await owner.PostAsJsonAsync(handlingPath, returnRequest, token), token);
        var afterReturn = handled.GetProperty("items").EnumerateArray().Single(item => Id(item) == Id(rejectedItem));
        Assert.Equal(1, afterReturn.GetProperty("pendingRejectedQuantity").GetInt64());
        Assert.Equal(0, afterReturn.GetProperty("replacementRequestedQuantity").GetInt64());
        var replayed = await OkAsync(await owner.PostAsJsonAsync(handlingPath, returnRequest, token), token);
        Assert.Equal(1, replayed.GetProperty("items").EnumerateArray().Single(item => Id(item) == Id(rejectedItem)).GetProperty("returnedRejectedQuantity").GetInt64());
        using var pastDate = await owner.PostAsJsonAsync(handlingPath,
            returnRequest with { OperationKey = Guid.NewGuid(), Resolution = "REPLACEMENT", ExpectedOn = today.AddDays(-1) }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, pastDate.StatusCode);
        using var dateWithoutReplacement = await owner.PostAsJsonAsync(handlingPath,
            returnRequest with { OperationKey = Guid.NewGuid(), ExpectedOn = today.AddDays(2) }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, dateWithoutReplacement.StatusCode);
        var replacement = returnRequest with { OperationKey = Guid.NewGuid(), Resolution = "REPLACEMENT", ExpectedOn = today.AddDays(2) };
        var requested = await OkAsync(await owner.PostAsJsonAsync(handlingPath, replacement, token), token);
        var resolvedItem = requested.GetProperty("items").EnumerateArray().Single(item => Id(item) == Id(rejectedItem));
        Assert.Equal(0, resolvedItem.GetProperty("pendingRejectedQuantity").GetInt64());
        Assert.Equal(1, resolvedItem.GetProperty("replacementRequestedQuantity").GetInt64());
        var handlingAudit = await db.AuditLogs.Where(log => log.EntityId == Id(draft) && log.Action == "REJECTED_GOODS_RETURN")
            .Select(log => log.NewValues).ToListAsync(token);
        Assert.Contains(handlingAudit, payload =>
        {
            using var json = System.Text.Json.JsonDocument.Parse(payload!);
            return json.RootElement.TryGetProperty("expectedOn", out var date) && date.ValueKind == System.Text.Json.JsonValueKind.String &&
                date.GetString() == today.AddDays(2).ToString("yyyy-MM-dd");
        });
        using var changedReplay = await owner.PostAsJsonAsync(handlingPath, replacement with { ExpectedOn = today.AddDays(3) }, token);
        Assert.Equal(HttpStatusCode.Conflict, changedReplay.StatusCode);
        using var overHandled = await owner.PostAsJsonAsync(handlingPath, replacement with { OperationKey = Guid.NewGuid() }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overHandled.StatusCode);
        Assert.Equal(9500m, requested.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(1095, await db.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));
        Assert.Equal(1, await db.StockMovements.CountAsync(token));
        progress = await OkAsync(await owner.GetAsync(plans + "/" + Id(plan), token), token);
        Assert.Equal(5, progress.GetProperty("lines")[0].GetProperty("remainingBaseQuantity").GetInt64());
        using var cannotReverse = await owner.PostAsJsonAsync(receipts + "/" + Id(draft) + "/reverse",
            new GoodsReceiptCorrectionRequest("Reverse after handling", Guid.NewGuid()), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cannotReverse.StatusCode);
        var stockedItem = requested.GetProperty("items").EnumerateArray().Single(item => Id(item) == Id(rejectedItem));
        var stockReturnPath = receipts + "/" + Id(draft) + "/supplier-returns";
        var stockReturn = new GoodsReceiptCorrectionRequest("Return accepted stock", Guid.NewGuid(),
            [new(Id(stockedItem), 1)], "REPLACEMENT", today.AddDays(2));
        using var refundWithDate = await owner.PostAsJsonAsync(stockReturnPath,
            stockReturn with { Resolution = "REFUND", OperationKey = Guid.NewGuid() }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refundWithDate.StatusCode);
        using var pastReplacementDate = await owner.PostAsJsonAsync(stockReturnPath,
            stockReturn with { ExpectedOn = today.AddDays(-1), OperationKey = Guid.NewGuid() }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, pastReplacementDate.StatusCode);
        await OkAsync(await owner.PostAsJsonAsync(stockReturnPath, stockReturn, token), token);
        var stockReturnAudit = await db.AuditLogs.Where(log => log.EntityId == Id(draft) && log.Action == "SUPPLIER_RETURN")
            .Select(log => log.NewValues).SingleAsync(token);
        using var stockReturnJson = System.Text.Json.JsonDocument.Parse(stockReturnAudit!);
        Assert.Equal(today.AddDays(2).ToString("yyyy-MM-dd"), stockReturnJson.RootElement.GetProperty("expectedOn").GetString());
        Assert.Equal(1094, await db.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));
        Assert.Equal(2, await db.StockMovements.CountAsync(token));

        var returnsPage = await OkAsync(await owner.GetAsync(receipts + "/returns", token), token);
        progress = await OkAsync(await owner.GetAsync(plans + "/" + Id(plan), token), token);
        Assert.Equal(6, progress.GetProperty("lines")[0].GetProperty("remainingBaseQuantity").GetInt64());
        var rejectedReplacement = returnsPage.GetProperty("data").GetProperty("items").EnumerateArray()
            .Single(row => row.GetProperty("source").GetString() == "REJECTED_GOODS" && row.GetProperty("resolution").GetString() == "REPLACEMENT");
        var replacementDraft = await OkAsync(await owner.PostAsJsonAsync(receipts + "/returns/" + Id(rejectedReplacement) + "/receipts",
            new CreateReplacementReceiptRequest(Guid.NewGuid()), token), token);
        Assert.Equal(Id(plan), replacementDraft.GetProperty("purchasePlanId").GetGuid());
        await OkAsync(await owner.PostAsJsonAsync(receipts + "/" + Id(replacementDraft) + "/items",
            new GoodsReceiptItemRequest(fixture.StoreProductId, fixture.PackagingId, 1, 100, "QUALITY-REPLACEMENT", ExpiryDate: today.AddYears(1)), token), token);
        var replacementSubmitted = await OkAsync(await owner.PostAsync(receipts + "/" + Id(replacementDraft) + "/submit", null, token), token);
        if (replacementSubmitted.GetProperty("status").GetString() != "CONFIRMED")
            await OkAsync(await owner.PostAsync(receipts + "/" + Id(replacementDraft) + "/confirm", null, token), token);
        progress = await OkAsync(await owner.GetAsync(plans + "/" + Id(plan), token), token);
        Assert.Equal(5, progress.GetProperty("lines")[0].GetProperty("remainingBaseQuantity").GetInt64());

        MultipartFormDataContent Form()
        {
            book.SaveAs(exportStream);
            var form = new MultipartFormDataContent();
            form.Add(new StringContent(importKey.ToString()), "idempotencyKey");
            form.Add(new StringContent("true"), "confirmNewDelivery");
            form.Add(new StringContent("Confirmed separate test delivery"), "newDeliveryReason");
            form.Add(new ByteArrayContent(exportStream.ToArray()), "file", "Quality.xlsx");
            return form;
        }
    }

    [CreditDbFact]
    public async Task Replacement_tracking_links_accepted_new_receipts_once_and_preserves_stock()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var owner = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var supplier = await Supplier(owner, token);
        const string route = "/api/goods-receipts";
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        var original = await Receive(supplier, 12, 6, "ORIGINAL");
        var originalItem = original.GetProperty("items")[0];
        var handle = route + "/" + Id(original) + "/rejected-returns";
        await OkAsync(await owner.PostAsJsonAsync(handle,
            new RejectedGoodsReturnRequest("Damaged", Guid.NewGuid(), "REPLACEMENT", [new(Id(originalItem), 5)]), token), token);
        await OkAsync(await owner.PostAsJsonAsync(handle,
            new RejectedGoodsReturnRequest("Return only", Guid.NewGuid(), "RETURN", [new(Id(originalItem), 1)]), token), token);
        await OkAsync(await owner.PostAsJsonAsync(route + "/" + Id(original) + "/supplier-returns",
            new GoodsReceiptCorrectionRequest("Accepted goods return", Guid.NewGuid(), [new(Id(originalItem), 1)], "REPLACEMENT"), token), token);
        var tracking = await OkAsync(await owner.GetAsync(route + "/returns", token), token);
        Assert.Equal(3, tracking.GetProperty("data").GetProperty("totalCount").GetInt64());
        Assert.Equal(2, tracking.GetProperty("summary").GetProperty("waiting").GetInt32());
        var cases = tracking.GetProperty("data").GetProperty("items").EnumerateArray().ToArray();
        var rejected = cases.Single(row => row.GetProperty("source").GetString() == "REJECTED_GOODS" && row.GetProperty("resolution").GetString() == "REPLACEMENT");
        var stocked = cases.Single(row => row.GetProperty("source").GetString() == "STOCK");
        Assert.Contains(cases, row => row.GetProperty("status").GetString() == "RETURNED");
        var first = await Receive(supplier, 2, 0, "REPLACE-1");
        var second = await Receive(supplier, 4, 1, "REPLACE-2");
        var foreignSupplier = Id(await OkAsync(await owner.PostAsJsonAsync("/api/suppliers", new {name = "Other supplier", code = "OTHER-SUP"}, token), token));
        var wrongSupplier = await Receive(foreignSupplier, 2, 0, "OTHER");
        var linkPath = route + "/returns/" + Id(rejected) + "/link-receipt";
        var request = new ReceiptReplacementRequest(Id(first), Guid.NewGuid(), [new(Id(originalItem), Id(first.GetProperty("items")[0]), 2)]);
        using var wrong = await owner.PostAsJsonAsync(linkPath, new ReceiptReplacementRequest(Id(wrongSupplier), Guid.NewGuid(),
            [new(Id(originalItem), Id(wrongSupplier.GetProperty("items")[0]), 1)]), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        using var sameReceipt = await owner.PostAsJsonAsync(linkPath, request with {ReceiptId = Id(original), OperationKey = Guid.NewGuid()}, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, sameReceipt.StatusCode);
        using var scope = fixture.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var stockBefore = await db.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token);
        var movementsBefore = await db.StockMovements.CountAsync(token);
        var partial = await OkAsync(await owner.PostAsJsonAsync(linkPath, request, token), token);
        Assert.Equal("PARTIAL", partial.GetProperty("status").GetString());
        Assert.Equal(2, partial.GetProperty("lines")[0].GetProperty("deliveredBaseQuantity").GetInt64());
        Assert.Equal(3, partial.GetProperty("lines")[0].GetProperty("remainingBaseQuantity").GetInt64());
        var replay = await OkAsync(await owner.PostAsJsonAsync(linkPath, request, token), token);
        Assert.Equal(2, replay.GetProperty("lines")[0].GetProperty("deliveredBaseQuantity").GetInt64());
        using var changed = await owner.PostAsJsonAsync(linkPath, request with {Lines = [new(Id(originalItem), Id(first.GetProperty("items")[0]), 1)]}, token);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        using var doubleAllocation = await owner.PostAsJsonAsync(route + "/returns/" + Id(stocked) + "/link-receipt", request with {OperationKey = Guid.NewGuid()}, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, doubleAllocation.StatusCode);
        var secondItem = Id(second.GetProperty("items")[0]);
        using var includesRejected = await owner.PostAsJsonAsync(linkPath, new ReceiptReplacementRequest(Id(second), Guid.NewGuid(), [new(Id(originalItem), secondItem, 4)]), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, includesRejected.StatusCode);
        var completed = await OkAsync(await owner.PostAsJsonAsync(linkPath,
            new ReceiptReplacementRequest(Id(second), Guid.NewGuid(), [new(Id(originalItem), secondItem, 3)]), token), token);
        Assert.Equal("COMPLETED", completed.GetProperty("status").GetString());
        Assert.Equal(5, completed.GetProperty("lines")[0].GetProperty("deliveredBaseQuantity").GetInt64());
        Assert.Equal(2, completed.GetProperty("deliveries").GetArrayLength());
        Assert.Equal(stockBefore, await db.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));
        Assert.Equal(movementsBefore, await db.StockMovements.CountAsync(token));
        var firstRead = await OkAsync(await owner.GetAsync(route + "/" + Id(first), token), token);
        Assert.Equal(2, firstRead.GetProperty("items")[0].GetProperty("replacementAllocatedBaseQuantity").GetInt64());
        using var reversed = await owner.PostAsJsonAsync(route + "/" + Id(first) + "/reverse", new GoodsReceiptCorrectionRequest("Reverse linked", Guid.NewGuid()), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reversed.StatusCode);
        using var returnedAgain = await owner.PostAsJsonAsync(route + "/" + Id(first) + "/supplier-returns",
            new GoodsReceiptCorrectionRequest("Return linked", Guid.NewGuid(), [new(Id(first.GetProperty("items")[0]), 1)], "REFUND"), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, returnedAgain.StatusCode);
        var filtered = await OkAsync(await owner.GetAsync(route + "/returns?status=COMPLETED&pageSize=1", token), token);
        Assert.Equal(1, filtered.GetProperty("data").GetProperty("totalCount").GetInt64());
        Assert.Equal(1, filtered.GetProperty("summary").GetProperty("waiting").GetInt32());
        Assert.Equal(1, filtered.GetProperty("summary").GetProperty("completed").GetInt32());
        var list = await OkAsync(await owner.GetAsync(route + "?search=" + original.GetProperty("receiptNumber").GetString(), token), token);
        var listed = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal("CONFIRMED", listed.GetProperty("status").GetString());
        Assert.Equal("PARTIAL", listed.GetProperty("replacementStatus").GetString());
        Assert.Empty(listed.GetProperty("pendingRejected").EnumerateArray());

        async Task<System.Text.Json.JsonElement> Receive(Guid supplierId, long received, long rejected, string lot)
        {
            var draft = await OkAsync(await owner.PostAsJsonAsync(route, new CreateGoodsReceiptRequest(supplierId,
                Items: [new(fixture.StoreProductId, fixture.PackagingId, received, 100, lot,
                    ExpiryDate: today.AddYears(1), RejectedQuantity: rejected, QualityNote: rejected > 0 ? "Damaged" : null)]), token), token);
            var path = route + "/" + Id(draft);
            var submitted = await OkAsync(await owner.PostAsync(path + "/submit", null, token), token);
            return submitted.GetProperty("status").GetString() == "CONFIRMED" ? submitted :
                await OkAsync(await owner.PostAsync(path + "/confirm", null, token), token);
        }
    }

    [CreditDbFact]
    public async Task Replacement_receipts_are_created_from_request_and_automatically_link_only_accepted_stock()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var owner = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var supplier = await Supplier(owner, token);
        const string route = "/api/goods-receipts";
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        var original = await OkAsync(await owner.PostAsJsonAsync(route, new CreateGoodsReceiptRequest(supplier, Items:
            [new(fixture.StoreProductId, fixture.PackagingId, 6, 100, "AUTO-A", ExpiryDate: today.AddYears(1), RejectedQuantity: 2),
             new(fixture.StoreProductId, fixture.PackagingId, 6, 100, "AUTO-B", ExpiryDate: today.AddYears(1), RejectedQuantity: 3)]), token), token);
        original = await Confirm(Id(original));
        await OkAsync(await owner.PostAsJsonAsync(route + "/" + Id(original) + "/rejected-returns",
            new RejectedGoodsReturnRequest("Replace defects", Guid.NewGuid(), "REPLACEMENT", original.GetProperty("items").EnumerateArray()
                .Select(item => new RejectedGoodsReturnLine(Id(item), item.GetProperty("rejectedQuantity").GetInt64())).ToArray()), token), token);
        var tracking = await OkAsync(await owner.GetAsync(route + "/returns", token), token);
        var requestId = Id(Assert.Single(tracking.GetProperty("data").GetProperty("items").EnumerateArray()));
        var createPath = route + "/returns/" + requestId + "/receipts";
        var key = new CreateReplacementReceiptRequest(Guid.NewGuid());
        var first = await OkAsync(await owner.PostAsJsonAsync(createPath, key, token), token);
        Assert.Equal("DRAFT", first.GetProperty("status").GetString());
        Assert.Empty(first.GetProperty("items").EnumerateArray());
        Assert.Equal(Id(original), first.GetProperty("originalReceiptId").GetGuid());
        Assert.Equal(requestId, first.GetProperty("replacementReturnId").GetGuid());
        Assert.Equal(5, Assert.Single(first.GetProperty("plannedItems").EnumerateArray()).GetProperty("suggestedPurchaseQuantity").GetInt64());
        Assert.Equal(Id(first), Id(await OkAsync(await owner.PostAsJsonAsync(createPath, key, token), token)));
        Assert.Equal(Id(first), Id(await OkAsync(await owner.PostAsJsonAsync(createPath, new CreateReplacementReceiptRequest(Guid.NewGuid()), token), token)));
        using var scope = fixture.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var stockBefore = await db.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token);
        var movementCount = await db.StockMovements.CountAsync(token);
        await Add(Id(first), 3, 1, "NEW-A");
        await Confirm(Id(first));
        var partial = await Case();
        Assert.Equal("PARTIAL", partial.GetProperty("status").GetString());
        Assert.Equal(2, partial.GetProperty("lines").EnumerateArray().Sum(line => line.GetProperty("deliveredBaseQuantity").GetInt64()));
        Assert.Equal(stockBefore + 2, await db.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));
        var second = await OkAsync(await owner.PostAsJsonAsync(createPath, new CreateReplacementReceiptRequest(Guid.NewGuid()), token), token);
        Assert.NotEqual(Id(first), Id(second));
        await Add(Id(second), 3, 0, "NEW-B");
        await Confirm(Id(second));
        Assert.Equal("COMPLETED", (await Case()).GetProperty("status").GetString());
        Assert.Equal(stockBefore + 5, await db.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));
        Assert.Equal(movementCount + 2, await db.StockMovements.CountAsync(token));
        await OkAsync(await owner.PostAsync(route + "/" + Id(second) + "/confirm", null, token), token);
        Assert.Equal(stockBefore + 5, await db.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));
        using var completed = await owner.PostAsJsonAsync(createPath, new CreateReplacementReceiptRequest(Guid.NewGuid()), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, completed.StatusCode);

        async Task Add(Guid id, long received, long rejected, string lot) =>
            await OkAsync(await owner.PostAsJsonAsync(route + "/" + id + "/items", new GoodsReceiptItemRequest(fixture.StoreProductId,
                fixture.PackagingId, received, 100, lot, ExpiryDate: today.AddYears(1), RejectedQuantity: rejected), token), token);
        async Task<System.Text.Json.JsonElement> Confirm(Guid id)
        {
            var submitted = await OkAsync(await owner.PostAsync(route + "/" + id + "/submit", null, token), token);
            return submitted.GetProperty("status").GetString() == "CONFIRMED" ? submitted :
                await OkAsync(await owner.PostAsync(route + "/" + id + "/confirm", null, token), token);
        }
        async Task<System.Text.Json.JsonElement> Case() => Assert.Single((await OkAsync(await owner.GetAsync(route + "/returns", token), token))
            .GetProperty("data").GetProperty("items").EnumerateArray());
    }

    [CreditDbFact]
    public async Task Replacement_excel_uses_shared_template_imports_new_receipts_and_auto_links_partial_deliveries()
    {
        var token = TestContext.Current.CancellationToken;
        var importKey = Guid.NewGuid();
        await using var fixture = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, fixture);
        using var owner = await host.ClientAsync(fixture.User.UserId!.Value, "STORE_OWNER", token);
        var supplier = await Supplier(owner, token);
        const string route = "/api/goods-receipts";
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        var original = await OkAsync(await owner.PostAsJsonAsync(route, new CreateGoodsReceiptRequest(supplier, Items:
            [new(fixture.StoreProductId, fixture.PackagingId, 10, 100, "EXCEL-ORIGINAL", ExpiryDate: today.AddYears(1), RejectedQuantity: 5)]), token), token);
        await Confirm(Id(original));
        await OkAsync(await owner.PostAsJsonAsync(route + "/" + Id(original) + "/rejected-returns",
            new RejectedGoodsReturnRequest("Excel replacement", Guid.NewGuid(), "REPLACEMENT", [new(Id(original.GetProperty("items")[0]), 5)]), token), token);
        var returned = Assert.Single((await OkAsync(await owner.GetAsync(route + "/returns", token), token)).GetProperty("data").GetProperty("items").EnumerateArray());
        var returnId = Id(returned);
        var exportPath = route + "/returns/" + returnId + "/order-excel";
        var firstBytes = await owner.GetByteArrayAsync(exportPath, token);
        using var exportBuffer = new MemoryStream();
        using var nextExportBuffer = new MemoryStream();
        using var book = new ClosedXML.Excel.XLWorkbook(new MemoryStream(firstBytes));
        Assert.Equal(new[] {"Thông tin đơn hàng", "Nhập hàng", "Sản phẩm", "Hướng dẫn"}, book.Worksheets.Select(sheet => sheet.Name).ToArray());
        Assert.Equal(16, book.Worksheet("Nhập hàng").Row(5).CellsUsed().Count());
        Assert.Equal("Giao bù", book.Worksheet("Thông tin đơn hàng").Cell("B8").GetString());
        Assert.Equal(returnId.ToString(), book.Worksheet("Thông tin đơn hàng").Cell("B19").GetString());
        Assert.Equal(5m, book.Worksheet("Nhập hàng").Cell("G6").GetValue<decimal>());
        Assert.True(book.Worksheet("Thông tin đơn hàng").Cell("B19").Style.Protection.Locked);
        using var scope = fixture.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(1, await db.GoodsReceipts.CountAsync(token));
        Fill(book, 3, 1, "DELIVERY-1");
        var preview = await OkAsync(await owner.PostAsync(route + "/import/preview", Form(book), token), token);
        Assert.Equal(1, preview.GetProperty("validRowCount").GetInt32());
        Assert.Equal(returnId, preview.GetProperty("header").GetProperty("replacementReturnId").GetGuid());
        using (var invalidForm = Form(book))
        {
            invalidForm.Add(new StringContent(Guid.NewGuid().ToString()), "replacementReturnId");
            using var mismatch = await owner.PostAsync(route + "/import/preview", invalidForm, token);
            Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        }
        var first = await OkAsync(await owner.PostAsync(route + "/import", Form(book), token), token);
        Assert.NotEqual(Id(original), Id(first));
        Assert.Equal(Id(original), first.GetProperty("originalReceiptId").GetGuid());
        Assert.Equal(Id(first), Id(await OkAsync(await owner.PostAsync(route + "/import", Form(book), token), token)));
        await Confirm(Id(first));
        var partial = Assert.Single((await OkAsync(await owner.GetAsync(route + "/returns", token), token)).GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal("PARTIAL", partial.GetProperty("status").GetString());
        Assert.Equal(2, partial.GetProperty("lines")[0].GetProperty("deliveredBaseQuantity").GetInt64());
        using var next = new ClosedXML.Excel.XLWorkbook(new MemoryStream(await owner.GetByteArrayAsync(exportPath, token)));
        Assert.Equal(2m, next.Worksheet("Nhập hàng").Cell("F6").GetValue<decimal>());
        Assert.Equal(3m, next.Worksheet("Nhập hàng").Cell("G6").GetValue<decimal>());
        Fill(next, 4, 0, "DELIVERY-2");
        importKey = Guid.NewGuid();
        var tooMany = await OkAsync(await owner.PostAsync(route + "/import/preview", Form(next), token), token);
        Assert.Equal(0, tooMany.GetProperty("validRowCount").GetInt32());
        using var blocked = await owner.PostAsync(route + "/import", Form(next), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
        Fill(next, 3, 0, "DELIVERY-2");
        var second = await OkAsync(await owner.PostAsync(route + "/import", Form(next), token), token);
        await Confirm(Id(second));
        var completed = Assert.Single((await OkAsync(await owner.GetAsync(route + "/returns", token), token)).GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal("COMPLETED", completed.GetProperty("status").GetString());
        Assert.Equal(2, completed.GetProperty("deliveries").GetArrayLength());
        Assert.Equal(Id(second), Id(await OkAsync(await owner.PostAsync(route + "/import", Form(next), token), token)));
        Assert.Equal(1010, await db.InventoryLotBalances.SumAsync(balance => balance.QuantityOnHand, token));
        Assert.Equal(3, await db.StockMovements.CountAsync(token));

        void Fill(ClosedXML.Excel.XLWorkbook workbook, long received, long rejected, string reference)
        {
            var header = workbook.Worksheet("Thông tin đơn hàng");
            header.Cell("B10").Value = today.ToString("yyyy-MM-dd");
            header.Cell("B12").Value = reference; header.Cell("B14").Value = reference;
            var sheet = workbook.Worksheet("Nhập hàng");
            sheet.Cell("H6").Value = received; sheet.Cell("I6").Value = 100; sheet.Cell("J6").Value = reference;
            sheet.Cell("L6").Value = today.AddYears(1).ToDateTime(TimeOnly.MinValue); sheet.Cell("N6").Value = rejected;
        }
        MultipartFormDataContent Form(ClosedXML.Excel.XLWorkbook workbook)
        {
            var buffer = ReferenceEquals(workbook, book) ? exportBuffer : nextExportBuffer;
            buffer.Position = 0; workbook.SaveAs(buffer);
            var form = new MultipartFormDataContent();
            form.Add(new StringContent(importKey.ToString()), "idempotencyKey");
            form.Add(new StringContent("true"), "confirmNewDelivery");
            form.Add(new StringContent("Confirmed separate test delivery"), "newDeliveryReason");
            form.Add(new ByteArrayContent(buffer.ToArray()), "file", "GiaoBu.xlsx"); return form;
        }
        async Task Confirm(Guid id)
        {
            var submitted = await OkAsync(await owner.PostAsync(route + "/" + id + "/submit", null, token), token);
            if (submitted.GetProperty("status").GetString() != "CONFIRMED")
                await OkAsync(await owner.PostAsync(route + "/" + id + "/confirm", null, token), token);
        }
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
