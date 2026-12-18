using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Stores.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Stores;

// The system operates one active store. Update changes only the editable details; code and status stay as they are.
// The change and its audit row are saved together; invoices already issued keep the details they were issued with.
public sealed class StoreService(IAgriSageDbContext context, ICurrentUserService user, AuditTrail audit) : IStoreService
{
    public async Task<StoreResponse> GetAsync(CancellationToken cancellationToken)
    {
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var store = await context.Stores.AsNoTracking().SingleOrDefaultAsync(s => s.Id == storeId, cancellationToken)
            ?? throw new NotFoundException("Store", storeId);
        return ToResponse(store);
    }

    public async Task<StoreResponse> UpdateAsync(StoreRequest request, CancellationToken cancellationToken)
    {
        if (user.UserId is null) throw new ForbiddenException();
        var storeId = await ActiveStore.GetIdAsync(context, cancellationToken);
        var store = await context.Stores.SingleOrDefaultAsync(s => s.Id == storeId, cancellationToken)
            ?? throw new NotFoundException("Store", storeId);

        var before = Snapshot(store);
        store.UpdateDetails(request.Name.Trim(), Texts.Clean(request.PhoneNumber), ContactNormalizer.NormalizeEmail(request.Email),
            Texts.Clean(request.TaxCode), request.AddressLine.Trim(), Texts.Clean(request.Ward), Texts.Clean(request.District),
            request.Province.Trim());
        audit.Record("STORE_UPDATED", "STORE", store.Id, store.Id, before, Snapshot(store));
        await context.SaveChangesAsync(cancellationToken);
        return ToResponse(store);
    }

    private static object Snapshot(Store s) =>
        new { s.Name, s.AddressLine, s.Ward, s.District, s.Province, s.PhoneNumber, s.Email, s.TaxCode };

    private static StoreResponse ToResponse(Store s) =>
        new(s.Id, s.Code, s.Name, s.AddressLine, s.Ward, s.District, s.Province, s.PhoneNumber, s.Email, s.TaxCode,
            EnumText.Format(s.Status), s.UpdatedAt);
}
