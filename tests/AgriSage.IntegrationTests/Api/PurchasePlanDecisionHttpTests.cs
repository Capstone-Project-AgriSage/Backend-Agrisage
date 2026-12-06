using System.Net;
using System.Net.Http.Json;
using AgriSage.Application.Common.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Api;

public sealed class PurchasePlanDecisionHttpTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task Cancellation_requires_a_reason_before_any_database_write(string? reason)
    {
        using var client = Client("STORE_OWNER");
        using var response = await client.PostAsJsonAsync($"/api/inventory/purchase-plans/{Guid.NewGuid()}/cancel",
            new { reason }, TestContext.Current.CancellationToken);
        Assert.Equal(reason is null ? HttpStatusCode.BadRequest : HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Cancellation_rejects_an_overlong_reason()
    {
        using var client = Client("STORE_OWNER");
        using var response = await client.PostAsJsonAsync($"/api/inventory/purchase-plans/{Guid.NewGuid()}/cancel",
            new { reason = new string('x', 1001) }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Theory]
    [InlineData("SALES_STAFF")]
    [InlineData("FARMER")]
    public async Task Only_the_owner_can_cancel_a_plan(string role)
    {
        using var client = Client(role);
        using var response = await client.PostAsJsonAsync($"/api/inventory/purchase-plans/{Guid.NewGuid()}/cancel",
            new { reason = "Không tiếp tục nhập hàng" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private HttpClient Client(string role)
    {
        var client = factory.CreateClient();
        var token = factory.Services.GetRequiredService<IAccessTokenService>().Issue(Guid.NewGuid(), role);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token.Value);
        return client;
    }
}
