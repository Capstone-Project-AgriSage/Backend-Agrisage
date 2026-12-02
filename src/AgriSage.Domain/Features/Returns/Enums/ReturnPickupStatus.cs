namespace AgriSage.Domain.Features.Returns.Enums;

// ASSIGNED → PICKED_UP | FAILED | CANCELLED (database design §35.28). Only ASSIGNED and PICKED_UP are open.
public enum ReturnPickupStatus
{
    Assigned,
    PickedUp,
    Failed,
    Cancelled
}
