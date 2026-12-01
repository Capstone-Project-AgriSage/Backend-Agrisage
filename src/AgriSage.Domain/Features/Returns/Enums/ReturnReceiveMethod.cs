namespace AgriSage.Domain.Features.Returns.Enums;

// How the returned goods reach the store (database design §35.28): the customer brings them, or the store sends
// a delivery staff member to collect them.
public enum ReturnReceiveMethod
{
    CustomerDropOff,
    StorePickup
}
