using AgriSage.Application.Common.Interfaces;

namespace AgriSage.Application.Features.Credit;

internal sealed record CreditPrincipal
{
    public static IQueryable<Domain.Features.Credit.Entities.CreditReservation> ActiveReservations(IAgriSageDbContext db, Guid storeId) =>
        db.CreditReservations.Where(r => r.StoreId == storeId &&
            (r.Status == Domain.Features.Credit.Enums.CreditReservationStatus.Active ||
             r.Status == Domain.Features.Credit.Enums.CreditReservationStatus.PartiallyConsumed));

    public Guid FarmerId { get; init; }
    public decimal Amount { get; init; }

    // Keep the ledger's full receivable for collection. Only goods consume credit.
    public static IQueryable<CreditPrincipal> ForStore(IAgriSageDbContext db, Guid storeId) =>
        from a in db.DebtAccounts
        join e in db.DebtEntries on a.Id equals e.DebtAccountId
        where a.StoreId == storeId && e.OutstandingAmount > 0
        select new CreditPrincipal
        {
            FarmerId = a.FarmerProfileId,
            Amount = e.OutstandingAmount - e.InterestOutstanding - e.OverdueInterestOutstanding
        };
}
