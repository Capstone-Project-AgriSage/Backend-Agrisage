using System.Security.Cryptography;
using System.Text.Json;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Inventory.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

// The owning use case holds the store lock and saves this marker with its writes.
internal sealed class InventoryWriteReplay<TRequest>(
    IAgriSageDbContext context, Guid storeId, Guid actorId, string operation, Guid key, TRequest request)
{
    private readonly string requestHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));

    public async Task<InventoryWriteOperation?> FindAsync(CancellationToken token)
    {
        if (key == Guid.Empty)
            throw new BusinessRuleException("The operation key must be a non-empty UUID.");
        var previous = await context.InventoryWriteOperations.AsNoTracking().SingleOrDefaultAsync(
            entry => entry.StoreId == storeId && entry.ActorId == actorId &&
                entry.Operation == operation && entry.RequestKey == key, token);
        if (previous is not null && previous.RequestHash != requestHash)
            throw new ConflictException("The operation key was already used with a different request.");
        return previous;
    }

    public void Record(Guid resultId, DateTimeOffset now, Guid? relatedResultId = null) =>
        context.InventoryWriteOperations.Add(new InventoryWriteOperation(
            storeId, actorId, operation, key, requestHash, resultId, relatedResultId, now));
}
