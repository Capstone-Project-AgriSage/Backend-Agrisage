using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Inventory;
using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace AgriSage.IntegrationTests.Infrastructure.Debt;

public sealed class SharedCropSeasonCalendarDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static async Task<T> Run<TService, T>(CreditTestDatabase e, Func<TService, Task<T>> action) where TService : notnull
    {
        using var scope = e.Scope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    [CreditDbFact]
    public async Task Migration_preserves_existing_seasons_and_backfills_the_new_calendar()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token, "20261205150929_AutomaticSafetyStock");
        using var scope = e.Scope();
        var db = scope.ServiceProvider.GetRequiredService<AgriSageDbContext>();
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO crop_seasons (id, store_id, code, name, order_window_start, harvest_start, harvest_end,
                grace_days, payment_due_date, created_at, updated_at)
            VALUES ({id}, {e.StoreId}, 'OLD', 'Legacy season', '2026-10-01', '2027-02-15', '2027-03-15',
                30, '2027-04-14', now(), now())
            """, Token);
        await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Token);
        var season = await db.CropSeasons.AsNoTracking().SingleAsync(s => s.Id == id, Token);
        Assert.Equal(new DateOnly(2026, 10, 1), season.StartsOn);
        Assert.Equal(new DateOnly(2027, 3, 15), season.EndsOn);
        Assert.Equal(new DateOnly(2027, 4, 14), season.PaymentDueDate);
        Assert.Null(season.Region);
    }

    [CreditDbFact]
    public async Task Generated_codes_and_linked_calendars_are_consistent_and_unique()
    {
        await using var e = await CreditTestDatabase.StartAsync(Token);
        var request = new CreateCropSeasonRequest(null, "Đông Xuân 2026–2027", new(2027, 2, 15), new(2027, 3, 15),
            OrderWindowStart: new(2026, 10, 1), StartsOn: new(2027, 1, 15), EndsOn: new(2027, 4, 30), Region: "Mekong");
        var season = await Run<ICropSeasonService, CropSeasonResponse>(e, s => s.CreateAsync(request, Token));
        Assert.Equal("DX-2027", season.Code);
        var next = await Run<ICropSeasonService, CropSeasonResponse>(e, s => s.CreateAsync(request with {
            OrderWindowStart = null, HarvestStart = new(2027, 7, 15), HarvestEnd = new(2027, 8, 15),
            StartsOn = new(2027, 5, 1), EndsOn = new(2027, 8, 31) }, Token));
        Assert.Equal("DX-2027-2", next.Code);
        var ruleRequest = new SeasonalRuleWriteRequest("Prepare", "WRONG", "WRONG", new(2026, 1, 1), new(2026, 2, 1),
            14, [new(e.StoreProductId, 500)], CropSeasonId: season.Id);
        var rule = await Run<ISeasonalRuleService, SeasonalRuleResponse>(e, s => s.SaveAsync(null, ruleRequest, Token));
        Assert.Equal((season.Id, "RICE", "Mekong", season.StartsOn, season.EndsOn),
            (rule.CropSeasonId, rule.CropType, rule.Region, (DateOnly?)rule.StartsOn, (DateOnly?)rule.EndsOn));
        season = await Run<ICropSeasonService, CropSeasonResponse>(e, s => s.GetAsync(season.Id, Token));
        Assert.Equal(rule.Id, season.SeasonalRuleId);
        await Assert.ThrowsAsync<ConflictException>(() => Run<ISeasonalRuleService, SeasonalRuleResponse>(e,
            s => s.SaveAsync(null, ruleRequest, Token)));
        var changed = await Run<ICropSeasonService, CropSeasonResponse>(e, s => s.UpdateAsync(season.Id,
            new(season.Name, season.HarvestStart, season.HarvestEnd, season.GraceDays, season.Version,
                StartsOn: new(2027, 1, 10), EndsOn: new(2027, 5, 1), Region: "South"), Token));
        var synced = await Run<ISeasonalRuleService, SeasonalRuleResponse>(e, s => s.GetAsync(rule.Id, Token));
        Assert.Equal((changed.StartsOn, changed.EndsOn, "South"), ((DateOnly?)synced.StartsOn, (DateOnly?)synced.EndsOn, synced.Region));
        Assert.Equal(season.PaymentDueDate, changed.PaymentDueDate);
        Assert.True(synced.Version > rule.Version);
        await Assert.ThrowsAsync<ConflictException>(() => Run<ISeasonalRuleService, SeasonalRuleResponse>(e,
            s => s.SaveAsync(rule.Id, ruleRequest with { Version = rule.Version }, Token)));
    }
}
