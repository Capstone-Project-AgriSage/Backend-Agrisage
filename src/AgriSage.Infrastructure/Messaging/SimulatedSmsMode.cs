using Microsoft.Extensions.Configuration;

namespace AgriSage.Infrastructure.Messaging;

// Whether the API runs with the simulated SMS provider: MessageDelivery:SmsProvider = Simulated (no SMS leaves the machine,
// nothing is charged, the message is kept for the Admin page and, in Development, the anonymous outbox page). A value that
// is not a known provider is rejected by the options validation at startup, so only the environment rule is checked here.
public static class SimulatedSmsMode
{
    public static bool IsSimulated(IConfiguration configuration) =>
        string.Equals(configuration[$"MessageDelivery:{nameof(MessageDeliveryOptions.SmsProvider)}"]?.Trim(),
            MessageDeliveryOptions.SimulatedSmsProvider, StringComparison.OrdinalIgnoreCase);

    // A deployed demo server may run without real SMS only when someone said so on purpose (2026-11-30, lead decision).
    public static bool IsAllowedOutsideDevelopment(IConfiguration configuration) =>
        configuration.GetValue<bool>($"MessageDelivery:{nameof(MessageDeliveryOptions.AllowSimulatedSmsOutsideDevelopment)}");

    public static void EnsureAllowed(bool simulated, bool isDevelopment, bool allowedOutsideDevelopment = false)
    {
        if (simulated && !isDevelopment && !allowedOutsideDevelopment)
        {
            throw new InvalidOperationException(
                $"MessageDelivery:SmsProvider={MessageDeliveryOptions.SimulatedSmsProvider} sends no SMS: outside Development it also " +
                $"needs MessageDelivery:{nameof(MessageDeliveryOptions.AllowSimulatedSmsOutsideDevelopment)}=true.");
        }
    }
}
