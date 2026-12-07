using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Stores;
using AgriSage.IntegrationTests.Infrastructure.Authentication;
using AgriSage.IntegrationTests.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.IntegrationTests.Infrastructure.Stores;

// STORE.md against PostgreSQL; every session rolls back, so the real store row is never changed.
public sealed class StoreDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static StoreService ServiceFor(OperationsTestEnvironment e) => new(e.Context, e.Current, e.Audit);

    private static StoreRequest Request(string name = "Cua hang AgriSage") =>
        new(name, "12 Duong 3/2", "Can Tho", "Xuan Khanh", "Ninh Kieu", "0901234567", "Store@Example.TEST", "1234567890");

    [RealDbFact]
    public async Task Get_returns_the_active_store_details()
    {
        await using var e = await OperationsTestEnvironment.CreateAsync();
        var store = await ServiceFor(e).GetAsync(Token);
        Assert.Equal(e.Store.Id, store.Id);
        Assert.Equal(e.Store.Code, store.Code);
        Assert.Equal(e.Store.Name, store.Name);
        Assert.Equal("ACTIVE", store.Status, ignoreCase: true);
    }

    [RealDbFact]
    public async Task Update_saves_the_details_cleans_the_text_and_keeps_code_and_status()
    {
        await using var e = await OperationsTestEnvironment.CreateAsync();
        e.Current.Role = "STORE_OWNER";
        var code = e.Store.Code; var status = e.Store.Status;

        var response = await ServiceFor(e).UpdateAsync(
            Request("  Cua hang AgriSage  ") with { Ward = "  Xuan Khanh ", PhoneNumber = " 0901234567 " }, Token);

        Assert.Equal("Cua hang AgriSage", response.Name);
        Assert.Equal("Xuan Khanh", response.Ward);
        Assert.Equal("0901234567", response.PhoneNumber);
        Assert.Equal("store@example.test", response.Email); // normalised like every stored email
        Assert.Equal("1234567890", response.TaxCode);

        await using var check = e.Database.NewContext();
        var saved = await check.Stores.AsNoTracking().SingleAsync(s => s.Id == e.Store.Id, Token);
        Assert.Equal("Cua hang AgriSage", saved.Name);
        Assert.Equal("12 Duong 3/2", saved.AddressLine);
        Assert.Equal("Can Tho", saved.Province);
        Assert.Equal("Ninh Kieu", saved.District);
        Assert.Equal(code, saved.Code);
        Assert.Equal(status, saved.Status);
    }

    [RealDbFact]
    public async Task Blank_optional_fields_clear_the_stored_values()
    {
        await using var e = await OperationsTestEnvironment.CreateAsync();
        e.Current.Role = "STORE_OWNER";
        var service = ServiceFor(e);
        await service.UpdateAsync(Request(), Token);

        var cleared = await service.UpdateAsync(new StoreRequest("Cua hang AgriSage", "12 Duong 3/2", "Can Tho", " ", "", "", " ", ""), Token);

        Assert.Null(cleared.Ward); Assert.Null(cleared.District); Assert.Null(cleared.PhoneNumber);
        Assert.Null(cleared.Email); Assert.Null(cleared.TaxCode);
    }

    [RealDbFact]
    public async Task Update_writes_one_audit_row_with_the_old_and_new_values_in_the_same_save()
    {
        await using var e = await OperationsTestEnvironment.CreateAsync();
        e.Current.Role = "STORE_OWNER";
        var oldName = e.Store.Name;

        await ServiceFor(e).UpdateAsync(Request("Cua hang moi"), Token);

        await using var check = e.Database.NewContext();
        var row = await check.AuditLogs.AsNoTracking().SingleAsync(a => a.Action == "STORE_UPDATED" && a.EntityId == e.Store.Id, Token);
        Assert.Equal("STORE", row.EntityType);
        Assert.Equal(e.Store.Id, row.StoreId);
        Assert.Equal(e.User.Id, row.ActorUserId);
        Assert.Contains(oldName, row.OldValues!);
        Assert.Contains("Cua hang moi", row.NewValues!);
    }

    [RealDbFact]
    public async Task Update_without_a_signed_in_user_is_refused_and_changes_nothing()
    {
        await using var e = await OperationsTestEnvironment.CreateAsync();
        var oldName = e.Store.Name;
        e.Current.UserId = null;

        await Assert.ThrowsAsync<ForbiddenException>(() => ServiceFor(e).UpdateAsync(Request("Should not save"), Token));

        await using var check = e.Database.NewContext();
        Assert.Equal(oldName, (await check.Stores.AsNoTracking().SingleAsync(s => s.Id == e.Store.Id, Token)).Name);
        Assert.False(await check.AuditLogs.AsNoTracking().AnyAsync(a => a.Action == "STORE_UPDATED" && a.EntityId == e.Store.Id, Token));
    }
}
