using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

// Advice at the counter (api-flows/ADVISORY.md section 7b): a sales member asks for the customer standing at the counter, gets
// the Farmer app's answer at that customer's price and sells exactly the proposed packagings. Only a registered customer's
// advice is logged.
public sealed class CounterAdvisoryEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact]
    public async Task Staff_advise_a_walk_in_and_a_registered_customer_and_sell_the_proposed_quantity()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        await host.GrantDefaultsAsync(RoleCode.Farmer, "FARMER", token);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Sale Staff", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        using var farmer = await host.ClientAsync(e.FarmerUserId, "FARMER", token);
        Guid productId;
        using (var s = e.Scope())
        {
            productId = (await s.ServiceProvider.GetRequiredService<AgriSageDbContext>().StoreProducts.AsNoTracking()
                .SingleAsync(x => x.Id == e.StoreProductId, token)).ProductId;
        }

        var problem = Id(await OkAsync(await owner.PostAsJsonAsync("/api/diseases",
            new { code = "COUNTER_BLAST", name = "Đạo ôn tại quầy", problemType = "DISEASE" }, token), token));

        async Task<JsonElement> AdviseAsync(Guid? customer, decimal? area = 10_000m) =>
            await OkAsync(await staff.PostAsJsonAsync("/api/advisory/recommendations",
                new { diseaseId = problem, areaSqm = area, farmerProfileId = customer, queryText = "dao on" }, token), token);

        // Found without accents; a draft link is not offered to the counter either.
        var found = await OkAsync(await staff.GetAsync("/api/advisory/problems?search=dao on tai quay", token), token);
        Assert.Equal(problem, Id(Assert.Single(found.GetProperty("items").EnumerateArray())));
        var link = Id(await OkAsync(await owner.PostAsJsonAsync($"/api/diseases/{problem}/products", new
        {
            productId, recommendationGroup = "PROTECTION", doseText = "2 chai/ha", registrationSource = "TT 75/2025 Phụ lục I",
            dosePerHaBase = 2m, applications = 1, preHarvestDays = 14,
        }, token), token));
        Assert.Equal("NO_APPROVED_PRODUCT", (await AdviseAsync(null)).GetProperty("emptyReason").GetString());
        await OkAsync(await owner.PostAsync($"/api/disease-products/{link}/approve", null, token), token);

        // The registered customer's group has its own, lower price list.
        var group = await OkAsync(await owner.PostAsJsonAsync("/api/customer-groups", new { name = "Khách tư vấn" }, token), token);
        var list = await OkAsync(await owner.PostAsJsonAsync("/api/price-lists",
            new { name = "Giá khách tư vấn", effectiveFrom = DateTimeOffset.UtcNow.AddHours(-1) }, token), token);
        await OkAsync(await owner.PutAsJsonAsync($"/api/price-lists/{Id(list)}/items", new
        {
            items = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, sellingPrice = 900_000m } },
        }, token), token);
        await OkAsync(await owner.PostAsync($"/api/price-lists/{Id(list)}/activate", null, token), token);
        await OkAsync(await owner.PutAsJsonAsync($"/api/customer-groups/{Id(group)}/price-list", new { priceListId = Id(list) }, token), token);
        await OkAsync(await owner.PutAsJsonAsync($"/api/customers/{e.FarmerId}/group",
            new { customerGroupId = Id(group), reason = "Khách quen" }, token), token);

        // Walk-in: walk-in price (1,000,000 a bottle), no session.
        var walkIn = await AdviseAsync(null);
        Assert.Equal(JsonValueKind.Null, walkIn.GetProperty("sessionId").ValueKind);
        Assert.Equal(2_000_000m, Plan(walkIn).GetProperty("totalAmount").GetDecimal());
        Assert.Equal(0, (await SessionsAsync(owner, token)).GetArrayLength());

        // Registered: the group price; one session in the customer's name, reused when the area is corrected.
        await AdviseAsync(e.FarmerId, 5_000m);
        var advice = await AdviseAsync(e.FarmerId);
        var plan = Plan(advice);
        Assert.Equal(1_800_000m, plan.GetProperty("totalAmount").GetDecimal());
        var logged = Assert.Single((await SessionsAsync(owner, token)).EnumerateArray());
        Assert.Equal(advice.GetProperty("sessionId").GetGuid(), Id(logged));
        Assert.Equal(e.FarmerId, Id(logged.GetProperty("farmer")));
        Assert.Equal(10_000m, logged.GetProperty("areaSqm").GetDecimal());
        Assert.False(logged.GetProperty("boughtWithin7Days").GetBoolean());
        using (var s = e.Scope())
        {
            // The audit trail names the staff member, not the customer.
            var actors = await s.ServiceProvider.GetRequiredService<AgriSageDbContext>().AuditLogs.AsNoTracking()
                .Where(a => a.Action == "ADVISORY_RECOMMENDED").Select(a => a.ActorUserId).Distinct().ToListAsync(token);
            Assert.Equal(staffId, Assert.Single(actors));
        }

        // The same answer as the customer sees in the app.
        var own = await OkAsync(await farmer.PostAsJsonAsync("/api/me/advisory/recommendations",
            new { diseaseId = problem, areaSqm = 10_000m }, token), token);
        Assert.Equal(Plan(own).GetRawText(), plan.GetRawText());

        // The proposed packagings go straight into the counter sale at the advised amount.
        var line = Assert.Single(plan.GetProperty("lines").EnumerateArray());
        var quantity = line.GetProperty("quantity").GetInt64();
        var sale = await OkAsync(await staff.PostAsJsonAsync("/api/counter-sales", new
        {
            customerType = "REGISTERED", farmerProfileId = e.FarmerId,
            items = new[]
            {
                new
                {
                    storeProductId = e.StoreProductId, productPackagingId = line.GetProperty("productPackagingId").GetGuid(), quantity,
                    lots = new[] { new { inventoryLotId = e.LotId, baseQuantity = quantity } },
                },
            },
        }, token), token);
        Assert.Equal(1_800_000m, sale.GetProperty("order").GetProperty("totalAmount").GetDecimal());
        Assert.True(Assert.Single((await SessionsAsync(owner, token)).EnumerateArray()).GetProperty("boughtWithin7Days").GetBoolean());

        // Unknown customer, switched-off problem.
        Assert.Equal(HttpStatusCode.NotFound, (await staff.PostAsJsonAsync("/api/advisory/recommendations",
            new { diseaseId = problem, farmerProfileId = Guid.NewGuid() }, token)).StatusCode);
        await OkAsync(await owner.PostAsync($"/api/diseases/{problem}/deactivate", null, token), token);
        Assert.Equal(HttpStatusCode.NotFound, (await staff.PostAsJsonAsync("/api/advisory/recommendations",
            new { diseaseId = problem }, token)).StatusCode);
    }

    private static Guid Id(JsonElement x) => x.GetProperty("id").GetGuid();

    private static JsonElement Plan(JsonElement advice) =>
        Assert.Single(advice.GetProperty("protection").EnumerateArray()).GetProperty("plan");

    private static async Task<JsonElement> SessionsAsync(HttpClient client, CancellationToken token) =>
        (await OkAsync(await client.GetAsync("/api/advisory/sessions", token), token)).GetProperty("items");
}
