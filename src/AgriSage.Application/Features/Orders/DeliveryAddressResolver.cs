using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Orders;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Orders;

// Shared address ownership, normalization and immutable snapshot for orders and returns.
public static class DeliveryAddressResolver
{
    public static async Task<(DeliveryAddress Address, Guid? SourceAddressId)> ResolveDeliveryAddressAsync(
        IAgriSageDbContext context, Guid? customerUserId, Guid? addressId, DeliveryAddressRequest? typed, CancellationToken cancellationToken)
    {
        if ((addressId is null) == (typed is null))
        {
            throw new BusinessRuleException("A DELIVERY order needs exactly one of addressId or deliveryAddress.");
        }

        if (addressId is { } id)
        {
            var saved = customerUserId is { } userId
                ? await context.UserAddresses.AsNoTracking()
                    .FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId, cancellationToken)
                : null;

            return saved is null
                ? throw new BusinessRuleException("addressId must be one of the customer's saved addresses.")
                : (new DeliveryAddress(
                    saved.RecipientName, saved.RecipientPhone, saved.AddressLine, saved.Province, saved.Ward, saved.District,
                    saved.Latitude, saved.Longitude), id);
        }

        if (!ContactNormalizer.TryNormalizePhone(typed!.RecipientPhone, out var phone))
        {
            throw new BusinessRuleException("The recipient phone must be a valid Vietnamese mobile number.");
        }

        return (new DeliveryAddress(
            typed.RecipientName.Trim(), phone!, typed.AddressLine.Trim(), typed.Province.Trim(), Texts.Clean(typed.Ward),
            Texts.Clean(typed.District), typed.Latitude, typed.Longitude), null);
    }

}
