using System.Net;
using System.Net.Http.Json;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Infrastructure.Persistence;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

public class FarmerStockEndToEndTests(StaffHttpTests.StaffApiFactory factory) : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact]
    public async Task Stock_reserved_after_adding_to_cart_blocks_cart_growth_checkout_and_payment_without_losing_the_line()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        await host.GrantDefaultsAsync(RoleCode.Farmer, "FARMER", token);
        using var farmer = await host.ClientAsync(e.FarmerUserId, "FARMER", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        var product = await OkAsync(await farmer.GetAsync($"/api/catalog/products/{e.StoreProductId}", token), token);
        var packaging = product.GetProperty("packagings").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == e.PackagingId);
        var available = packaging.GetProperty("availableQuantity").GetInt64();
        Assert.True(available >= 3);
        var add = new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 2L };
        await OkAsync(await farmer.PostAsJsonAsync("/api/me/cart/items", add, token), token);
        var checkout = new { source = "FARMER_MOBILE", settlementType = "FULL_PAYMENT", fulfillmentType = "PICKUP" };
        var pending = await OkAsync(await farmer.PostAsJsonAsync("/api/me/orders", checkout, token), token);
        var pendingId = pending.GetProperty("id").GetGuid();
        var cart = await OkAsync(await farmer.PostAsJsonAsync("/api/me/cart/items", add, token), token);
        var cartLineId = cart.GetProperty("items")[0].GetProperty("id").GetGuid();

        // Another ordinary order now holds all stock; the farmer has not refreshed their screen yet.
        var otherOrder = await OkAsync(await owner.PostAsJsonAsync("/api/orders", new {
            customerType = "WALK_IN", customerName = "TEST stock reservation", settlementType = "FULL_PAYMENT", fulfillmentType = "PICKUP",
            items = new[] { new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = available } }
        }, token), token);
        var otherId = otherOrder.GetProperty("id").GetGuid();
        await OkAsync(await owner.PostAsJsonAsync("/api/payments/cash", new {
            paymentContext = "ORDER_PAYMENT", orderId = otherId, amount = otherOrder.GetProperty("totalAmount").GetDecimal()
        }, token), token);
        await OkAsync(await owner.PostAsync($"/api/orders/{otherId}/confirm", null, token), token);

        cart = await OkAsync(await farmer.GetAsync("/api/me/cart", token), token);
        var line = Assert.Single(cart.GetProperty("items").EnumerateArray());
        Assert.Equal(2, line.GetProperty("quantity").GetInt64());
        Assert.Equal("OUT_OF_STOCK", line.GetProperty("stockStatus").GetString());
        Assert.Equal(0, line.GetProperty("availableQuantity").GetInt64());
        product = await OkAsync(await farmer.GetAsync($"/api/catalog/products/{e.StoreProductId}", token), token);
        Assert.Equal(0, product.GetProperty("packagings").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == e.PackagingId).GetProperty("availableQuantity").GetInt64());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await farmer.PostAsJsonAsync("/api/me/cart/items", add, token)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await farmer.PutAsJsonAsync($"/api/me/cart/items/{cartLineId}", new { quantity = 3 }, token)).StatusCode);
        await OkAsync(await farmer.PutAsJsonAsync($"/api/me/cart/items/{cartLineId}", new { quantity = 1 }, token), token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await farmer.PostAsJsonAsync("/api/me/orders", checkout, token)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await farmer.PostAsJsonAsync("/api/me/payments/payos", new { paymentContext = "ORDER_PAYMENT", orderId = pendingId }, token)).StatusCode);
        using var scope = e.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        Assert.Equal(2, await db.Orders.CountAsync(token));
        Assert.False(await db.Payments.AnyAsync(p => p.OrderId == pendingId, token));
    }
}
