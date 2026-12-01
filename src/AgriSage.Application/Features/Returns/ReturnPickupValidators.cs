using AgriSage.Application.Common;
using AgriSage.Application.Common.Validators;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using FluentValidation;

namespace AgriSage.Application.Features.Returns;

// Return pickup by delivery staff (FLOW_4 §6a).
public sealed class ReceiveMethodRequestValidator : AbstractValidator<ReceiveMethodRequest>
{
    public ReceiveMethodRequestValidator() =>
        RuleFor(r => r.ReceiveMethod).Must(v => EnumText.TryParse<ReturnReceiveMethod>(v, out _))
            .WithMessage("Receive method must be CUSTOMER_DROP_OFF or STORE_PICKUP.");
}

public sealed class AssignReturnPickupRequestValidator : AbstractValidator<AssignReturnPickupRequest>
{
    public AssignReturnPickupRequestValidator()
    {
        RuleFor(r => r.AssignedToUserId).NotEmpty();
        RuleFor(r => r.ContactName).NotEmpty().MaximumLength(SalesReturnPickup.MaxNameLength);
        RuleFor(r => r.ContactPhone).NotEmpty().MaximumLength(SalesReturnPickup.MaxPhoneLength);
        RuleFor(r => r.AddressLine).NotEmpty().MaximumLength(SalesReturnPickup.MaxAddressLineLength);
        RuleFor(r => r.Ward).MaximumLength(SalesReturnPickup.MaxAreaLength);
        RuleFor(r => r.District).MaximumLength(SalesReturnPickup.MaxAreaLength);
        RuleFor(r => r.Province).NotEmpty().MaximumLength(SalesReturnPickup.MaxAreaLength);
        RuleFor(r => r.Note).MaximumLength(SalesReturnPickup.MaxNoteLength);
    }
}

public sealed class ReturnPickedUpRequestValidator : AbstractValidator<ReturnPickedUpRequest>
{
    public ReturnPickedUpRequestValidator() =>
        RuleFor(r => r.ProofImageUrl).NotEmpty().MaximumLength(SalesReturnPickup.MaxProofUrlLength);
}

public sealed class ReturnPickupListRequestValidator : AbstractValidator<ReturnPickupListRequest>
{
    public ReturnPickupListRequestValidator()
    {
        Include(new PaginationRequestValidator());
        RuleFor(r => r.Status).Must(v => EnumText.TryParse<ReturnPickupStatus>(v, out _))
            .When(r => !string.IsNullOrWhiteSpace(r.Status))
            .WithMessage("Status must be ASSIGNED, PICKED_UP, FAILED or CANCELLED.");
    }
}
