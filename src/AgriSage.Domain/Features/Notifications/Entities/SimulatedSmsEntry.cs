using AgriSage.Domain.Common;
using AgriSage.Domain.Common.Exceptions;

namespace AgriSage.Domain.Features.Notifications.Entities;

// One SMS the simulated provider "sent" instead of a real one (DATABASE_DESIGN §35.27): a phone verification or password
// reset code, or a debt reminder. Kept so the Admin can read what the system sent on a demo server without real SMS.
// Append-only: written by the simulated provider, never changed; no soft delete.
public sealed class SimulatedSmsEntry : AuditableEntity
{
    public const int MaxDestinationLength = 20;
    public const int MaxPurposeLength = 50;
    public const int MaxCodeLength = 10;
    public const int MaxTextLength = 1000;

    private SimulatedSmsEntry()
    {
    }

    public SimulatedSmsEntry(string destination, string purpose, string? code, string text, DateTimeOffset sentAt)
    {
        destination = destination?.Trim() ?? string.Empty;
        if (destination.Length == 0 || destination.Length > MaxDestinationLength)
            throw new DomainException($"An SMS needs its phone number (at most {MaxDestinationLength} characters).");

        purpose = purpose?.Trim() ?? string.Empty;
        if (purpose.Length == 0 || purpose.Length > MaxPurposeLength)
            throw new DomainException($"An SMS needs its purpose (at most {MaxPurposeLength} characters).");

        code = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        if (code is { Length: > MaxCodeLength }) throw new DomainException($"An SMS code has at most {MaxCodeLength} characters.");

        // The record is for reading what was sent: a text longer than an SMS ever is gets cut, not refused.
        text ??= string.Empty;
        if (text.Length > MaxTextLength) text = text[..MaxTextLength];

        Destination = destination;
        Purpose = purpose;
        Code = code;
        Text = text;
        SentAt = sentAt;
    }

    public string Destination { get; private set; } = null!;

    public string Purpose { get; private set; } = null!;

    public string? Code { get; private set; }

    public string Text { get; private set; } = null!;

    public DateTimeOffset SentAt { get; private set; }
}
