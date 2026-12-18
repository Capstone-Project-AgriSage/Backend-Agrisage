using AgriSage.Application.Common;
using AgriSage.Application.Common.Validators;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using FluentValidation;
using AgriSage.Application.Features.Orders;

namespace AgriSage.Application.Features.Returns;

public sealed class ReturnItemRequestValidator : AbstractValidator<ReturnItemRequest>
{
    public ReturnItemRequestValidator()
    {
        RuleFor(r => r.OrderItemId).NotEmpty();
        RuleFor(r => r.ReturnedBaseQuantity).GreaterThan(0);
        RuleFor(r => r.DeliveryItemLotAllocationId).NotEqual(Guid.Empty);
        RuleFor(r => r.OriginalStockMovementItemId).NotEqual(Guid.Empty);
        RuleFor(r => r).Must(r => (r.DeliveryItemLotAllocationId is null) != (r.OriginalStockMovementItemId is null))
            .WithMessage("Exactly one fulfillment source is required.");
        RuleFor(r => r.ReasonCode).Must(v => v?.Trim().ToUpperInvariant() is
            "WRONG_PRODUCT" or "DAMAGED_PRODUCT" or "QUALITY_ISSUE" or "EXPIRED_PRODUCT" or
            "DELIVERY_DAMAGE" or "CUSTOMER_REJECTION" or "OTHER").WithMessage("Invalid return reason.");
    }
}
public sealed class CreateReturnRequestValidator : AbstractValidator<CreateReturnRequest>
{
    public CreateReturnRequestValidator()
    {
        RuleFor(r => r.OrderId).NotEmpty();
        RuleFor(r => r.Note).MaximumLength(1000);
        RuleFor(r => r.ReasonSummary).MaximumLength(1000);
        RuleFor(r => r.EvidenceImageUrl).MaximumLength(SalesReturnPickup.MaxProofUrlLength)
            .WithMessage("A photo of the returned goods is required.");
        RuleFor(r => r.Items).NotEmpty();
        RuleForEach(r => r.Items).NotNull().SetValidator(new ReturnItemRequestValidator());
        RuleFor(r => r.CollectionMethod).Must(v => v?.Trim().ToUpperInvariant() is "STORE_DROP_OFF" or "STAFF_PICKUP");
        RuleFor(r => r.PickupAddressId).NotEqual(Guid.Empty);
        RuleFor(r => r).Must(r => (r.PickupAddressId is null) != (r.PickupAddress is null))
            .When(r => r.CollectionMethod?.Trim().ToUpperInvariant() == "STAFF_PICKUP").WithMessage("Staff pickup needs exactly one pickup address.");
        RuleFor(r => r).Must(r => r.PickupAddressId is null && r.PickupAddress is null)
            .When(r => r.CollectionMethod?.Trim().ToUpperInvariant() == "STORE_DROP_OFF").WithMessage("A store drop-off has no pickup address.");
        RuleFor(r => r.PickupAddress!).SetValidator(new DeliveryAddressRequestValidator()).When(r => r.PickupAddress is not null);
        RuleFor(r => r.PickupAddress!.RecipientPhone).Must(v => ContactNormalizer.TryNormalizePhone(v, out _))
            .When(r => r.PickupAddress is not null).WithMessage("A valid Vietnamese mobile number is required.");
    }
}
public sealed class AssignReturnPickupRequestValidator : AbstractValidator<AssignReturnPickupRequest>
{
    public AssignReturnPickupRequestValidator()
    {
        RuleFor(r => r.StoreMemberId).NotEmpty();
        RuleFor(r => r.Note).MaximumLength(SalesReturnPickup.MaxNoteLength);
    }
}

// FLOW_4 §6 pickup attempts: staff change how the goods reach the store.
public sealed class CollectionMethodRequestValidator : AbstractValidator<CollectionMethodRequest>
{
    public CollectionMethodRequestValidator()
    {
        RuleFor(r => r.CollectionMethod).Must(v => v?.Trim().ToUpperInvariant() is SalesReturn.StoreDropOff or SalesReturn.StaffPickup)
            .WithMessage("Collection method must be STORE_DROP_OFF or STAFF_PICKUP.");
        RuleFor(r => r.PickupAddressId).NotEqual(Guid.Empty);
        RuleFor(r => r).Must(r => (r.PickupAddressId is null) != (r.PickupAddress is null))
            .When(r => r.CollectionMethod?.Trim().ToUpperInvariant() == SalesReturn.StaffPickup)
            .WithMessage("Staff pickup needs exactly one pickup address.");
        RuleFor(r => r).Must(r => r.PickupAddressId is null && r.PickupAddress is null)
            .When(r => r.CollectionMethod?.Trim().ToUpperInvariant() == SalesReturn.StoreDropOff)
            .WithMessage("A store drop-off has no pickup address.");
        RuleFor(r => r.PickupAddress!).SetValidator(new DeliveryAddressRequestValidator()).When(r => r.PickupAddress is not null);
        RuleFor(r => r.PickupAddress!.RecipientPhone).Must(v => ContactNormalizer.TryNormalizePhone(v, out _))
            .When(r => r.PickupAddress is not null).WithMessage("A valid Vietnamese mobile number is required.");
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
public sealed class ReturnReasonRequestValidator : AbstractValidator<ReturnReasonRequest>
{
    public ReturnReasonRequestValidator() => RuleFor(r => r.Reason).NotEmpty().MaximumLength(1000);
}
public sealed class ReturnInspectionRequestValidator : AbstractValidator<ReturnInspectionRequest>
{
    public ReturnInspectionRequestValidator()
    {
        RuleFor(r => r.ConditionStatus).Must(v => EnumText.TryParse<ReturnConditionStatus>(v, out var status)
            && status != ReturnConditionStatus.PendingInspection).WithMessage("Condition must be RESELLABLE, STORE_FAULT, DAMAGED, EXPIRED or UNUSABLE.");
        RuleFor(r => r.InspectionNote).MaximumLength(1000);
        RuleFor(r => r.InspectionNote).MaximumLength(ReturnInspectionPolicy.ExpiryNoteLimit).When(r => r.StoreResponsible
            && EnumText.TryParse<ReturnConditionStatus>(r.ConditionStatus, out var condition) && condition == ReturnConditionStatus.Expired);
        RuleFor(r => r.InspectionNote).NotEmpty().When(r => EnumText.TryParse<ReturnConditionStatus>(r.ConditionStatus, out var s)
            && (s == ReturnConditionStatus.StoreFault || s == ReturnConditionStatus.Expired && r.StoreResponsible)).WithMessage("Explain the store's responsibility for these goods.");
    }
}
public sealed class SalesReturnListRequestValidator : AbstractValidator<SalesReturnListRequest>
{
    public SalesReturnListRequestValidator()
    {
        Include(new PaginationRequestValidator());
        RuleFor(r => r.Status).Must(v => EnumText.TryParse<SalesReturnStatus>(v, out _)).When(r => !string.IsNullOrWhiteSpace(r.Status));
        RuleFor(r => r.OrderId).NotEqual(Guid.Empty);
        RuleFor(r => r.FarmerProfileId).NotEqual(Guid.Empty);
        RuleFor(r => r.Search).MaximumLength(100);
        RuleFor(r => r.PickupStatus).Must(v => EnumText.TryParse<ReturnPickupStatus>(v, out _))
            .When(r => !string.IsNullOrWhiteSpace(r.PickupStatus));
        RuleFor(r => r.FromDate).GreaterThan(DateOnly.MinValue);
        RuleFor(r => r.ToDate).GreaterThan(DateOnly.MinValue);
        RuleFor(r => r.ToDate).LessThan(DateOnly.MaxValue);
        RuleFor(r => r.ToDate).GreaterThanOrEqualTo(r => r.FromDate).When(r => r.FromDate is not null && r.ToDate is not null);
    }
}
