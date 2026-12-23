using AgriSage.Application.Common;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Credit.Entities;
using AgriSage.Domain.Features.Products.Entities;
using AgriSage.Domain.Features.Pricing.Entities;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using AgriSage.Domain.Features.Customers.Entities;
using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Debt.Enums;
using AgriSage.Domain.Features.Identity.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Domain.Features.Stores.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Infrastructure.Persistence.Seed;

// F3.20: a minimal demo data set for the debt-by-season flow, for a LOCAL or test database (the command refuses anything else):
// an owner and a Sale staff member, two seasons (one collecting and past its due date, one open for orders) and four customers —
// a normal debt, an overdue one, a disputed one and one rolled over to the open season. Needs the reference seed (roles, the active
// store). Idempotent: the owner's demo e-mail is the marker. It never starts reminders (T0) and sends nothing.
public sealed class DebtDemoSeeder(AgriSageDbContext context, IPasswordHashService passwords, IDateTimeProvider clock)
{
    public const string OwnerEmail = "demo.owner@agrisage.demo";
    public const string StaffEmail = "demo.staff@agrisage.demo";

    public sealed record Result(bool AlreadySeeded, int Users, int Seasons, int Customers, int Debts);

    public async Task<Result> SeedAsync(string password, CancellationToken token)
    {
        if (await context.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == OwnerEmail, token))
        {
            return new Result(true, 0, 0, 0, 0);
        }

        var store = await context.Stores.SingleOrDefaultAsync(s => s.Status == StoreStatus.Active, token)
            ?? throw new InvalidOperationException("No active store: run the reference seed first.");
        var roles = await context.Roles.ToDictionaryAsync(r => r.Code, token);
        foreach (var code in new[] { RoleCode.StoreOwner, RoleCode.SalesStaff, RoleCode.Farmer })
        {
            if (!roles.ContainsKey(code)) throw new InvalidOperationException("Roles are missing: run the reference seed first.");
        }

        var now = clock.UtcNow;
        var today = BusinessCalendar.Today(now);
        var hash = passwords.Hash(password);
        var owner = new User(roles[RoleCode.StoreOwner].Id, "Demo Owner", hash, OwnerEmail, null);
        var staff = new User(roles[RoleCode.SalesStaff].Id, "Demo Staff", hash, StaffEmail, null);
        context.AddRange(owner, staff, new StoreMember(store.Id, owner.Id), new StoreMember(store.Id, staff.Id));

        // Season A: harvest ended 90 days ago, due date 60 days ago (collecting, overdue). Season B opens on A's harvest start and
        // is open for orders now; its due date is ahead.
        var a = new CropSeason(store.Id, "DEMO-A", "Vụ demo A (đã qua hạn)", "Lúa", today.AddDays(-200), today.AddDays(-120), today.AddDays(-90), 30);
        var b = new CropSeason(store.Id, "DEMO-B", "Vụ demo B (đang nhận đơn)", "Lúa", a.HarvestStart, today.AddDays(30), today.AddDays(60), 30);
        context.AddRange(a, b);

        var regular = new CreditTier(store.Id, "DEMO", "Demo Thường", 20_000_000, 30);
        var loyal = new CreditTier(store.Id, "DEMO-LOYAL", "Demo Thân thiết", 20_000_000, 30, interestFreeMonths: 2);
        var vip = new CreditTier(store.Id, "DEMO-VIP", "Demo VIP", 20_000_000, 30, interestFreeMonths: 3);
        var zero = new CreditTier(store.Id, "DEMO-ZERO", "Demo miễn lãi trong hạn", 20_000_000, 30, interestFreeMonths: 0);
        regular.SetInterestRates(1m, 1.5m);
        loyal.SetInterestRates(0.8m, 1.2m);
        vip.SetInterestRates(0.5m, 1m);
        zero.SetInterestRates(0m, null);
        context.AddRange(regular, loyal, vip, zero);

        // Only a fresh demo store gets a default catalogue. Never replace a local price list.
        if (!await context.PriceLists.IgnoreQueryFilters().AnyAsync(p => p.StoreId == store.Id, token))
        {
            var unit = await context.Units.SingleAsync(u => u.Code == "BAG", token);
            var category = new Category("DEMO-FERT", "Phân bón demo");
            var product = new Product(category.Id, "DEMO-NPK", "Phân NPK demo");
            var kg = await context.Units.SingleAsync(u => u.Code == "KG", token);
            product.AddPackaging(kg.Id, 1, true, false, false, "ACTIVE", "Kg");
            var bag = product.AddPackaging(unit.Id, 50, false, true, true, "ACTIVE", "Bao 50 kg");
            var item = new StoreProduct(store.Id, product.Id);
            var lot = new InventoryLot(item.Id, "DEMO-LOT", expiryDate: today.AddYears(1));
            var change = lot.ReceiveStock(5000, 9000);
            lot.ConfirmPackaging(bag.Id, 50, 100, 0);
            var movement = new StockMovement(store.Id, "DEMO-IN", StockMovementType.StockIn, now, owner.Id);
            movement.AddItem(lot.Id, change);
            movement.Post(owner.Id, now);
            var prices = new PriceList(store.Id, "DEMO-PRICE", "Giá demo", now.AddDays(-1), isWalkInDefault: true);
            prices.Activate();
            context.AddRange(category, product, item, lot, movement, prices, new PriceListItem(prices.Id, item, bag, 600_000));
        }

        var debts = 0;
        DebtEntry Add(string name, string phone, decimal amount, CropSeason season, string number, CreditTier tier)
        {
            var user = new User(roles[RoleCode.Farmer].Id, name, hash, $"{number.ToLowerInvariant()}@agrisage.demo", phone);
            // Synthetic local accounts must not trigger an SMS during device tests.
            user.MarkPhoneVerified();
            var farmer = new FarmerProfile(user.Id);
            var account = new DebtAccount(store.Id, farmer.Id);
            var posting = account.CreateManualAdjustmentEntry(number, amount, season.PaymentDueDate, owner.Id, now,
                note: "Dữ liệu demo", originCropSeasonId: season.Id);
            context.AddRange(user, farmer, new FarmerCreditProfile(store.Id, farmer.Id, 20_000_000, owner.Id, now, tier.Id), account,
                posting.Entry, posting.Transaction);
            debts++;
            return posting.Entry;
        }

        Add("Nông dân demo - bình thường", "0900000001", 3_000_000, b, "DEMO-0001", regular);
        Add("Nông dân demo - quá hạn", "0900000002", 5_000_000, a, "DEMO-0002", loyal);
        Add("Nông dân demo - khiếu nại", "0900000003", 2_000_000, a, "DEMO-0003", zero).Dispute("Khách cho rằng đã trả một phần", owner.Id);
        Add("Nông dân demo - đã gia hạn", "0900000004", 4_000_000, a, "DEMO-0004", vip)
            .Rollover(b.Id, b.PaymentDueDate, DebtReasonCode.MatMua, "Sâu cuốn lá, mất mùa", owner.Id);

        await context.SaveChangesAsync(token);
        return new Result(false, 2, 2, 4, debts);
    }
}
