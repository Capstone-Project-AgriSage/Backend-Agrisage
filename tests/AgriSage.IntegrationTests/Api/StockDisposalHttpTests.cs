using System.Net;
using System.Net.Http.Json;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Permissions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgriSage.IntegrationTests.Api;

public class StockDisposalHttpTests(StaffHttpTests.StaffApiFactory factory) : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly Guid Id = Guid.NewGuid();
    private static HttpClient Client(WebApplicationFactory<Program> app, string? role) {
        var client = app.CreateClient();
        if (role is not null) client.DefaultRequestHeaders.Authorization = new("Bearer",
            app.Services.GetRequiredService<IAccessTokenService>().Issue(Guid.NewGuid(), role).Value);
        return client;
    }
    [Theory]
    [InlineData(null, 401)] [InlineData("FARMER", 403)] [InlineData("DELIVERY_STAFF", 403)]
    public async Task Non_operators_cannot_read_or_write_disposals(string? role, int expected)
    {
        using var client = Client(factory, role);
        Assert.Equal(expected, (int)(await client.GetAsync("/api/inventory/disposals", Token)).StatusCode);
        Assert.Equal(expected, (int)(await client.PostAsync("/api/inventory/disposals", null, Token)).StatusCode);
        Assert.Equal(expected, (int)(await client.PostAsync($"/api/inventory/disposals/{Id}/confirm", null, Token)).StatusCode);
    }
    [Fact]
    public async Task Sales_cannot_confirm_even_if_they_can_submit_a_request()
    {
        using var client = Client(factory, "SALES_STAFF");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/inventory/disposals/{Id}/confirm", null, Token)).StatusCode);
    }
    [Theory]
    [InlineData(true, HttpStatusCode.Created)]
    [InlineData(false, HttpStatusCode.Forbidden)]
    public async Task Sales_submission_uses_separate_permission_and_never_confirms(bool granted, HttpStatusCode expected)
    {
        await using var app = factory.WithWebHostBuilder(b => b.ConfigureServices(s => {
            s.RemoveAll<IStockDisposalService>(); s.AddSingleton<IStockDisposalService>(new DisposalStub());
            s.RemoveAll<IPermissionEvaluator>(); s.AddSingleton<IPermissionEvaluator>(new SubmitPermissions(granted));
        }));
        using var client = Client(app, "SALES_STAFF");
        using var response = await client.PostAsJsonAsync("/api/inventory/disposals", new CreateStockDisposalRequest(Id, 6, "EXPIRED", Guid.NewGuid()), Token);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/inventory/disposals/{Id}/confirm", null, Token)).StatusCode);
    }
    private sealed class SubmitPermissions(bool granted) : IPermissionEvaluator
    {
        public Task<bool> HasAsync(string code, CancellationToken token) => Task.FromResult(granted && code == "STOCK_DISPOSALS.CREATE");
        public Task<CurrentPermissionsResponse> CurrentAsync(CancellationToken token) => Task.FromResult(new CurrentPermissionsResponse("SALES_STAFF", null, 0, null, []));
    }
    [Fact]
    public async Task Invalid_requests_are_rejected_before_database_access()
    {
        using var client = Client(factory, "STORE_OWNER");
        foreach (var request in new[] {
            new CreateStockDisposalRequest(Guid.Empty, 1, "EXPIRED", Guid.NewGuid()),
            new CreateStockDisposalRequest(Id, 0, "EXPIRED", Guid.NewGuid()),
            new CreateStockDisposalRequest(Id, 1, "EXPIRED", Guid.Empty),
            new CreateStockDisposalRequest(Id, 1, "MANUAL_CORRECTION", Guid.NewGuid()),
            new CreateStockDisposalRequest(Id, 1, "EXPIRED", Guid.NewGuid(), new string('x', 1001)),
        }) Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/inventory/disposals", request, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/inventory/disposals?pageSize=0", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/inventory/disposals?status=INVALID", Token)).StatusCode);
    }
    [Fact]
    public async Task Sending_without_a_note_returns_pending_and_only_confirm_completes()
    {
        var stub = new DisposalStub();
        await using var app = factory.WithWebHostBuilder(b => b.ConfigureServices(s => {
            s.RemoveAll<IStockDisposalService>(); s.AddSingleton<IStockDisposalService>(stub);
        }));
        using var client = Client(app, "STORE_OWNER");
        var created = await client.PostAsJsonAsync("/api/inventory/disposals", new CreateStockDisposalRequest(Id, 6, "EXPIRED", Guid.NewGuid()), Token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.EndsWith($"/api/inventory/disposals/{Id}", created.Headers.Location!.ToString());
        Assert.Equal("PENDING_CONFIRMATION", (await created.Content.ReadFromJsonAsync<StockDisposalView>(Token))!.Status);
        Assert.Null(stub.Last!.Note);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/inventory/disposals", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/inventory/disposals/{Id}", Token)).StatusCode);
        var confirmed = await client.PostAsync($"/api/inventory/disposals/{Id}/confirm", null, Token);
        Assert.Equal("COMPLETED", (await confirmed.Content.ReadFromJsonAsync<StockDisposalView>(Token))!.Status);
    }
    private sealed class DisposalStub : IStockDisposalService
    {
        public CreateStockDisposalRequest? Last { get; private set; }
        private static StockDisposalView View(string status = "PENDING_CONFIRMATION") => new(Id, "SM-001", status,
            Id, Id, "FILIA-100", "Filia", "FIL-C1", "BOTTLE", new(2026, 11, 19), 6, 6, 0, 750000, "EXPIRED", null,
            Id, "Chủ cửa hàng", DateTimeOffset.UtcNow, null, null, null);
        public Task<StockDisposalView> CreateAsync(CreateStockDisposalRequest request, CancellationToken token) { Last = request; return Task.FromResult(View()); }
        public Task<StockDisposalView> GetAsync(Guid id, CancellationToken token) => Task.FromResult(View());
        public Task<PagedResult<StockDisposalView>> ListAsync(StockDisposalListRequest request, CancellationToken token) => Task.FromResult(new PagedResult<StockDisposalView>([View()], 1, 10, 1));
        public Task<StockDisposalView> ConfirmAsync(Guid id, CancellationToken token) => Task.FromResult(View("COMPLETED"));
        public Task<StockDisposalView> CancelAsync(Guid id, CancellationToken token) => Task.FromResult(View("CANCELLED"));
    }
}
