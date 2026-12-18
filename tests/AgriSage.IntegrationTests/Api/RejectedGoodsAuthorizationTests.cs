using System.Net;
using System.Net.Http.Json;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.GoodsReceipts;
using AgriSage.Application.Features.Permissions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgriSage.IntegrationTests.Api;

public class RejectedGoodsAuthorizationTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [Theory]
    [InlineData("SALES_STAFF", true, HttpStatusCode.UnprocessableEntity)]
    [InlineData("SALES_STAFF", false, HttpStatusCode.Forbidden)]
    [InlineData("STORE_OWNER", true, HttpStatusCode.UnprocessableEntity)]
    [InlineData("FARMER", true, HttpStatusCode.Forbidden)]
    [InlineData("DELIVERY_STAFF", true, HttpStatusCode.Forbidden)]
    public async Task Handling_uses_update_permission_without_granting_stock_confirmation(string role, bool grant, HttpStatusCode expected)
    {
        await using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(s => {
            s.RemoveAll<IPermissionEvaluator>(); s.AddSingleton<IPermissionEvaluator>(new Permissions(grant));
        }));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", app.Services.GetRequiredService<IAccessTokenService>().Issue(Guid.NewGuid(), role).Value);
        var token = TestContext.Current.CancellationToken;
        // Invalid business input reaches validation only after role and endpoint permission pass, without connecting to a DB.
        using var response = await client.PostAsJsonAsync($"/api/goods-receipts/{Guid.NewGuid()}/rejected-returns",
            new RejectedGoodsReturnRequest("", Guid.NewGuid(), "RETURN", []), token);
        Assert.Equal(expected, response.StatusCode);
        using var reverse = await client.PostAsJsonAsync($"/api/goods-receipts/{Guid.NewGuid()}/reverse", new { reason = "Test" }, token);
        Assert.Equal(HttpStatusCode.Forbidden, reverse.StatusCode);
    }
    private sealed class Permissions(bool grant) : IPermissionEvaluator
    {
        public Task<bool> HasAsync(string code, CancellationToken token) => Task.FromResult(grant && code == "GOODS_RECEIPTS.UPDATE");
        public Task<CurrentPermissionsResponse> CurrentAsync(CancellationToken token) => Task.FromResult(new CurrentPermissionsResponse("SALES_STAFF", null, 0, null, []));
    }
}
