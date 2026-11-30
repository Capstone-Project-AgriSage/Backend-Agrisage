using AgriSage.Application.Common.Models;
using AgriSage.Application.Common.Validators;
using FluentValidation;

namespace AgriSage.Application.Features.Notifications;

// "Tin nhắn hệ thống" for the Admin (AUTH_NOTIFICATIONS_OPERATIONS.md): the SMS the simulated provider "sent", codes included.
public sealed record SystemMessageListRequest : PaginationRequest
{
    // Part of the phone number, digits only (spaces are ignored).
    public string? Phone { get; init; }
}

// Purpose = PhoneVerification, PasswordReset or DebtReminder; Code = null for a debt reminder.
public sealed record SystemMessageResponse(Guid Id, DateTimeOffset SentAt, string Destination, string Purpose, string? Code, string Text);

public interface ISystemMessageService
{
    Task<PagedResult<SystemMessageResponse>> ListAsync(SystemMessageListRequest request, CancellationToken cancellationToken);
}

public sealed class SystemMessageListRequestValidator : AbstractValidator<SystemMessageListRequest>
{
    public SystemMessageListRequestValidator()
    {
        Include(new PaginationRequestValidator());
        RuleFor(r => r.Page).LessThanOrEqualTo(1_000_000);
        RuleFor(r => r.Phone).MaximumLength(20);
    }
}
