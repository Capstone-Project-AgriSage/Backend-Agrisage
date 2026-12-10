using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;
using FluentValidation;

namespace AgriSage.Application.Features.Orders;

public sealed record CounterDiscountPolicyView(decimal StaffMaxDiscountPercent, DateTimeOffset UpdatedAt);
public sealed record UpdateCounterDiscountPolicy(decimal StaffMaxDiscountPercent, DateTimeOffset ExpectedUpdatedAt);
public sealed class UpdateCounterDiscountPolicyValidator : AbstractValidator<UpdateCounterDiscountPolicy>
{
    public UpdateCounterDiscountPolicyValidator()
    {
        RuleFor(r => r.StaffMaxDiscountPercent).InclusiveBetween(0, 100).PrecisionScale(5, 2, true);
        RuleFor(r => r.ExpectedUpdatedAt).NotEmpty();
    }
}
public sealed class CounterDiscountPolicy(IAgriSageDbContext db, ICurrentUserService user, IRowLockService locks, AuditTrail audit)
{
    public async Task<CounterDiscountPolicyView> GetAsync(CancellationToken token)
    {
        Inventory.InventoryActors.Require(user);
        var id = await ActiveStore.GetIdAsync(db, token);
        return await db.Stores.AsNoTracking().Where(s => s.Id == id)
            .Select(s => new CounterDiscountPolicyView(s.StaffMaxDiscountPercent, s.UpdatedAt)).SingleAsync(token);
    }
    public async Task<CounterDiscountPolicyView> UpdateAsync(UpdateCounterDiscountPolicy request, CancellationToken token)
    {
        if (user.Role != "STORE_OWNER" || user.UserId is null) throw new ForbiddenException();
        await new UpdateCounterDiscountPolicyValidator().ValidateAndThrowAsync(request, token);
        var id = await ActiveStore.GetIdAsync(db, token);
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockStoreAsync(id, token);
        var store = await db.Stores.SingleAsync(s => s.Id == id, token);
        if (store.UpdatedAt != request.ExpectedUpdatedAt) throw new ConflictException("Cấu hình vừa thay đổi. Hãy tải lại trước khi lưu.");
        var before = store.StaffMaxDiscountPercent;
        store.ConfigureStaffDiscount(request.StaffMaxDiscountPercent);
        audit.Record("STAFF_DISCOUNT_LIMIT_UPDATED", "STORE", id, id, new { staffMaxDiscountPercent = before }, new { store.StaffMaxDiscountPercent });
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await GetAsync(token);
    }
}
