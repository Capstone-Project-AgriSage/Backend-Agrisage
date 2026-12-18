using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Application.Common.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Api;

// STORE.md: GET/PUT /api/store. Roles and validation are checked before any database access.
public class StoreHttpTests(StaffHttpTests.StaffApiFactory factory) : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private HttpClient ClientFor(string? role)
    {
        var client = factory.CreateClient();
        if (role != null)
        {
            var access = factory.Services.GetRequiredService<IAccessTokenService>().Issue(Guid.NewGuid(), role);
            client.DefaultRequestHeaders.Authorization = new("Bearer", access.Value);
        }
        return client;
    }

    [Fact]
    public async Task Store_details_require_authentication()
    {
        using var client = ClientFor(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/store", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync("/api/store", new { }, Token)).StatusCode);
    }

    [Theory]
    [InlineData("FARMER")]
    [InlineData("DELIVERY_STAFF")]
    public async Task Farmers_and_delivery_staff_can_neither_read_nor_change_the_store(string role)
    {
        using var client = ClientFor(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/store", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/store", ValidBody(), Token)).StatusCode);
    }

    // Sales Staff may read the store (it prints on every invoice) but never edit it, even with a valid body.
    [Fact]
    public async Task Sales_staff_cannot_change_the_store()
    {
        using var client = ClientFor("SALES_STAFF");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/store", ValidBody(), Token)).StatusCode);
    }

    [Theory]
    [InlineData("ADMIN")]
    [InlineData("STORE_OWNER")]
    public async Task Managers_reach_validation_and_get_field_messages(string role)
    {
        using var client = ClientFor(role);
        var response = await client.PutAsJsonAsync("/api/store", new { name = "", addressLine = "", province = "", email = "not-an-email", taxCode = "12" }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Token);
        foreach (var field in new[] { "name", "addressLine", "province", "email", "taxCode" })
            Assert.Contains(field, body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Swagger_exposes_the_store_route_with_both_methods()
    {
        using var client = ClientFor(null);
        using var json = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json", Token));
        var path = json.RootElement.GetProperty("paths").GetProperty("/api/store");
        Assert.True(path.TryGetProperty("get", out _));
        Assert.True(path.TryGetProperty("put", out _));
    }

    private static object ValidBody() => new
    {
        name = "Cua hang AgriSage", addressLine = "12 Duong 3/2", province = "Can Tho",
        phoneNumber = "0901234567", email = "store@example.test", taxCode = "1234567890"
    };
}
