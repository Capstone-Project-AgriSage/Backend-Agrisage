using System.Globalization;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text.Json;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Payments.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Payments;

// The owning use case holds the store lock and saves this marker with its writes.
internal sealed class FinancialWriteReplay<TRequest>(
    IAgriSageDbContext context, Guid storeId, Guid actorId, string operation, Guid key, TRequest request)
{
    private static readonly JsonSerializerOptions CanonicalJson = new() { Converters = { new CanonicalMoneyConverter() } };
    private readonly string requestHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, CanonicalJson)));

    // Decimal scale is a wire-format detail: 50, 50.0 and 50.00 describe the same money.
    private sealed class CanonicalMoneyConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetDecimal();
        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteRawValue(value.ToString("G29", CultureInfo.InvariantCulture));
    }

    public async Task<FinancialWriteOperation?> FindAsync(CancellationToken token)
    {
        if (key == Guid.Empty)
            throw new BusinessRuleException("The operation key must be a non-empty UUID.");
        var previous = await context.FinancialWriteOperations.AsNoTracking().SingleOrDefaultAsync(
            entry => entry.StoreId == storeId &&
                entry.Operation == operation && entry.RequestKey == key, token);
        if (previous is not null && previous.RequestHash != requestHash)
            throw new ConflictException("The operation key was already used with a different request.");
        return previous;
    }

    public void Record(Guid resultId, DateTimeOffset now, Guid? relatedResultId = null) =>
        context.FinancialWriteOperations.Add(new FinancialWriteOperation(
            storeId, actorId, operation, key, requestHash, resultId, relatedResultId, now));
}
