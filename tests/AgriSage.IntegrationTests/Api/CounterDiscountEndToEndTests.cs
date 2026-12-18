using System.Net;
using System.Net.Http.Json;
using AgriSage.Application.Features.Orders;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

public sealed class CounterDiscountEndToEndTests(StaffHttpTests.StaffApiFactory factory) : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    private static Guid Id(System.Text.Json.JsonElement value) => value.GetProperty("id").GetGuid();
    [CreditDbFact]
    public async Task Staff_discounts_are_bounded_owner_configures_inline_policy_and_direct_price_cannot_bypass_it()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "POS Staff", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);
        const string policyRoute = "/api/counter-sales/discount-policy";
        var policy = await OkAsync(await staff.GetAsync(policyRoute, token), token);
        Assert.Equal(5, policy.GetProperty("staffMaxDiscountPercent").GetDecimal());
        CounterSaleRequest Request(OrderDiscountRequest? discount = null, decimal? price = null) =>
            new("WALK_IN", [new(e.StoreProductId, e.PackagingId, 2, UnitPrice: price, OverrideReason: price.HasValue ? "Bypass" : null, Discount: discount)]);
        var regular = await OkAsync(await staff.PostAsJsonAsync("/api/counter-sales/preview", Request(), token), token);
        var listed = regular.GetProperty("items")[0].GetProperty("suggestedUnitPrice").GetDecimal();
        var discounted = await OkAsync(await staff.PostAsJsonAsync("/api/counter-sales/preview", Request(new("PERCENT", 5, "Khách hàng thân thiết")), token), token);
        Assert.Equal(listed * .95m, discounted.GetProperty("items")[0].GetProperty("unitPrice").GetDecimal());
        Assert.Equal(listed, discounted.GetProperty("items")[0].GetProperty("suggestedUnitPrice").GetDecimal());
        foreach (var invalid in new[] { Request(new("PERCENT", 6, "Over limit")), Request(new("AMOUNT", listed * .05m + 1m, "Over limit")), Request(price: listed * .95m) })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staff.PostAsJsonAsync("/api/counter-sales/preview", invalid, token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync("/api/counter-sales/preview", Request(new("PERCENT", 1, " ")), token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync("/api/counter-sales/preview", Request(new("AMOUNT", 1.2m, "Invalid fraction")), token)).StatusCode);
        var update = new UpdateCounterDiscountPolicy(10, policy.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PutAsJsonAsync(policyRoute, update, token)).StatusCode);
        var changed = await OkAsync(await owner.PutAsJsonAsync(policyRoute, update, token), token);
        Assert.Equal(10, changed.GetProperty("staffMaxDiscountPercent").GetDecimal());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(policyRoute, update with { StaffMaxDiscountPercent = 15 }, token)).StatusCode);
        await OkAsync(await staff.PostAsJsonAsync("/api/counter-sales/preview", Request(new("PERCENT", 6, "New limit")), token), token);
        var created = await OkAsync(await staff.PostAsJsonAsync("/api/orders", new CreateCounterOrderRequest("WALK_IN", "FULL_PAYMENT", "PICKUP",
            [new(e.StoreProductId, e.PackagingId, 2, Discount: new("AMOUNT", listed * .05m, "Mua số lượng lớn"))]), token), token);
        var line = created.GetProperty("items")[0];
        Assert.Equal(listed, line.GetProperty("suggestedUnitPrice").GetDecimal());
        Assert.Equal(listed * .95m, line.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(staffId, line.GetProperty("overriddenBy").GetGuid());
        Assert.Equal("Mua số lượng lớn", line.GetProperty("overrideReason").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staff.PutAsJsonAsync($"/api/orders/{Id(created)}/items/{Id(line)}/price", new { unitPrice = listed * .5m, reason = "Bypass" }, token)).StatusCode);
        await OkAsync(await owner.PutAsJsonAsync(policyRoute, new UpdateCounterDiscountPolicy(0, changed.GetProperty("updatedAt").GetDateTimeOffset()), token), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staff.PostAsJsonAsync("/api/counter-sales/preview", Request(new("PERCENT", 1, "Disabled")), token)).StatusCode);
        await OkAsync(await owner.PostAsJsonAsync("/api/counter-sales/preview", Request(new("PERCENT", 20, "Owner decision")), token), token);
        var after = await OkAsync(await staff.PostAsJsonAsync("/api/counter-sales/preview", Request(), token), token);
        Assert.Equal(listed, after.GetProperty("items")[0].GetProperty("unitPrice").GetDecimal());
    }

    [Theory]
    [InlineData("ADMIN")]
    [InlineData("SALES_STAFF")]
    [InlineData("DELIVERY_STAFF")]
    [InlineData("FARMER")]
    public async Task Only_store_owner_may_change_policy_even_with_admin_privileges(string role)
    {
        using var client = factory.CreateClient();
        var issuer = factory.Services.GetRequiredService<AgriSage.Application.Common.Interfaces.IAccessTokenService>();
        client.DefaultRequestHeaders.Authorization = new("Bearer", issuer.Issue(Guid.NewGuid(), role).Value);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/counter-sales/discount-policy", new UpdateCounterDiscountPolicy(20, DateTimeOffset.UtcNow), TestContext.Current.CancellationToken)).StatusCode);
    }
}
