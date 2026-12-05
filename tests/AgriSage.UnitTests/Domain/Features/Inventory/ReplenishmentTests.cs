using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Inventory;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Products.Entities;

namespace AgriSage.UnitTests.Domain.Features.Inventory;

public class ReplenishmentTests
{
    [Fact]
    public void Automatic_safety_matches_the_sales_velocity_example_and_purchase_rounding()
    {
        var rate = ReplenishmentMath.DailyDemand(180, 90, 30);
        var safety = ReplenishmentMath.EffectiveSafetyStock(true, 99, rate, 7);
        Assert.Equal(14, safety);
        Assert.Equal(28m, rate * 7 + safety);
        var target = ReplenishmentMath.Target(null, null, rate, 7, 14, safety, null);
        Assert.Equal(56, target);
        Assert.Equal(80, ReplenishmentMath.PurchaseQuantity(target, 10, 40));
        Assert.Equal(28, ReplenishmentMath.EffectiveSafetyStock(true, 99, 4, 7));
        Assert.Equal(3, ReplenishmentMath.EffectiveSafetyStock(true, 99, 0.3m, 7));
        Assert.Equal(0, ReplenishmentMath.EffectiveSafetyStock(true, 99, null, 7));
        Assert.Equal(0, ReplenishmentMath.EffectiveSafetyStock(true, 99, 2, 0));
        Assert.Equal(99, ReplenishmentMath.EffectiveSafetyStock(false, 99, 2, 7));
    }

    [Fact]
    public void Automatic_mode_keeps_the_manual_safety_setting_for_switching_back()
    {
        var product = new StoreProduct(Guid.NewGuid(), Guid.NewGuid());
        product.ConfigureReplenishment(true, null, 7, 9, 14);
        Assert.False(product.AutoSafetyStock);
        product.ConfigureAutoSafetyStock(true);
        Assert.True(product.AutoSafetyStock);
        Assert.Equal(9, product.SafetyStockBase);
        product.ConfigureAutoSafetyStock(false);
        Assert.Equal(9, product.SafetyStockBase);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(10, 12)]
    [InlineData(20, 24)]
    [InlineData(50, 60)]
    [InlineData(100, 108)]
    public void Order_quantity_rounds_to_the_purchase_packaging(long shortage, long expected) =>
        Assert.Equal(expected, ReplenishmentMath.PurchaseQuantity(shortage + 80, 80, 12));

    [Fact]
    public void Worked_example_covers_lead_time_safety_and_purchase_multiple_without_double_subtracting_stock()
    {
        var daily = ReplenishmentMath.DailyDemand(150, 30, 20);
        Assert.Equal(5m, daily);
        var target = ReplenishmentMath.Target(null, 30, daily, 4, 10, 10, null);
        Assert.Equal(80, target);
        Assert.Equal(60, ReplenishmentMath.PurchaseQuantity(target, 20, 12));
        Assert.Equal(72, ReplenishmentMath.PurchaseQuantity(target, 20, 24));
        Assert.Equal(4m, ReplenishmentMath.DaysRemaining(20, daily));
    }
    [Fact]
    public void Sparse_history_never_invents_dates_or_demand_and_can_use_manual_minimum()
    {
        Assert.Null(ReplenishmentMath.DailyDemand(100, 13, 3));
        Assert.Null(ReplenishmentMath.DailyDemand(100, 90, 2));
        Assert.Null(ReplenishmentMath.DaysRemaining(20, null));
        Assert.Null(ReplenishmentMath.DaysRemaining(20, 0));
        Assert.Null(ReplenishmentMath.Target(null, null, null, 7, 14, 0, null));
        Assert.Equal(50, ReplenishmentMath.Target(null, 50, null, 7, 14, 0, null));
        Assert.Equal(0m, ReplenishmentMath.DailyDemand(-100, 30, 3));
    }
    [Fact]
    public void Seasonal_target_is_a_floor_not_an_additional_order()
    {
        Assert.Equal(100, ReplenishmentMath.Target(100, 30, 5, 4, 10, 10, 70));
        Assert.Equal(130, ReplenishmentMath.Target(100, 30, 5, 4, 10, 10, 130));
        Assert.Equal(180, ReplenishmentMath.Target(100, 30, 5, 4, 10, 10, 180));
        Assert.Equal(0, ReplenishmentMath.PurchaseQuantity(100, 120, 12));
    }
    [Fact]
    public void Rule_rejects_invalid_dates_duplicates_and_negative_targets_before_mutating_items()
    {
        var today = new DateOnly(2026, 11, 2);
        Assert.Throws<DomainException>(() => new SeasonalRule(Guid.NewGuid(), "Season", "RICE", null, today, today.AddDays(-1), 14));
        var rule = new SeasonalRule(Guid.NewGuid(), "Season", "RICE", null, today, today.AddDays(30), 14);
        var product = Guid.NewGuid();
        rule.SetItems([(product, 100L, SeasonalPriority.High)], Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.Throws<DomainException>(() => rule.SetItems([(product, 10L, null), (product, 20L, null)], Guid.NewGuid(), DateTimeOffset.UtcNow));
        Assert.Throws<DomainException>(() => rule.SetItems([(product, 10L, (SeasonalPriority)99)], Guid.NewGuid(), DateTimeOffset.UtcNow));
        Assert.Equal(100, Assert.Single(rule.Items).TargetStockLevelBase);
        rule.SetItems([(product, 120L, null)], Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.Equal(120, Assert.Single(rule.Items).TargetStockLevelBase);
        Assert.Equal(SeasonalPriority.High, Assert.Single(rule.Items).Priority);
    }
    [Fact]
    public void Store_settings_reject_target_below_minimum_without_changing_valid_settings()
    {
        var product = new StoreProduct(Guid.NewGuid(), Guid.NewGuid(), minStockLevelBase: 30);
        product.ConfigureReplenishment(true, 100, 4, 10, 14);
        Assert.Throws<DomainException>(() => product.ConfigureReplenishment(true, 20, 4, 10, 14));
        Assert.Equal(100, product.TargetStockLevelBase);
    }
}
