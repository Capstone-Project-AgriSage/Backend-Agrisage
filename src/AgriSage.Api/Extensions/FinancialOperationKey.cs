using AgriSage.Application.Common.Exceptions;

namespace AgriSage.Api.Extensions;

internal static class FinancialOperationKey
{
    public static Guid Read(HttpRequest request, Guid? bodyKey)
    {
        var header = request.Headers["Idempotency-Key"];
        Guid? headerKey = null;
        if (header.Count > 0)
        {
            if (header.Count != 1 || !Guid.TryParse(header[0], out var parsed) || parsed == Guid.Empty)
                throw new BusinessRuleException("Idempotency-Key must be one non-empty UUID.");
            headerKey = parsed;
        }
        if (headerKey.HasValue && bodyKey.HasValue && headerKey != bodyKey)
            throw new ConflictException("Header and body operation keys differ.");
        return (headerKey ?? bodyKey) is { } key && key != Guid.Empty ? key
            : throw new BusinessRuleException("An Idempotency-Key header or operationKey UUID is required.");
    }
}
