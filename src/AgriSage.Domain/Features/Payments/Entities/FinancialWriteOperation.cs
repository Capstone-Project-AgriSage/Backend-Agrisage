using AgriSage.Domain.Common;

namespace AgriSage.Domain.Features.Payments.Entities;

public sealed class FinancialWriteOperation : BaseEntity
{
    private FinancialWriteOperation() { }

    public FinancialWriteOperation(Guid storeId, Guid actorId, string operation, Guid requestKey, string requestHash,
        Guid resultId, Guid? relatedResultId, DateTimeOffset recordedAt)
    {
        StoreId = storeId;
        ActorId = actorId;
        Operation = operation;
        RequestKey = requestKey;
        RequestHash = requestHash;
        ResultId = resultId;
        RelatedResultId = relatedResultId;
        RecordedAt = recordedAt;
    }

    public Guid StoreId { get; private set; }
    public Guid ActorId { get; private set; }
    public string Operation { get; private set; } = null!;
    public Guid RequestKey { get; private set; }
    public string RequestHash { get; private set; } = null!;
    public Guid ResultId { get; private set; }
    public Guid? RelatedResultId { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }
}
