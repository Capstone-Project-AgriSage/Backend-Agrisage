using Microsoft.Extensions.Configuration;

namespace AgriSage.Infrastructure.Payments;

// Which payment gateway the API runs with: PayOS:Mode = Real (default, the payOS adapter) or Simulated (in-memory, no money,
// see SimulatedPaymentGateway). An unknown value is a startup error rather than a silent fallback.
public static class PayOsMode
{
    public const string Real = "Real";

    public const string Simulated = "Simulated";

    public static bool IsSimulated(IConfiguration configuration)
    {
        var mode = configuration[$"{PayOsOptions.SectionName}:Mode"];
        if (string.IsNullOrWhiteSpace(mode) || mode.Trim().Equals(Real, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (mode.Trim().Equals(Simulated, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        throw new InvalidOperationException($"PayOS:Mode must be '{Real}' or '{Simulated}', not '{mode}'.");
    }

    public static bool IsAllowedOutsideDevelopment(IConfiguration configuration) =>
        configuration.GetValue<bool>($"{PayOsOptions.SectionName}:{nameof(PayOsOptions.AllowSimulatedOutsideDevelopment)}");

    // A deployed demo server must explicitly allow confirming payments without any money.
    public static void EnsureAllowed(bool simulated, bool isDevelopment, bool allowedOutsideDevelopment = false)
    {
        if (simulated && !isDevelopment && !allowedOutsideDevelopment)
        {
            throw new InvalidOperationException(
                $"PayOS:Mode={Simulated} moves no money: outside Development it also needs " +
                $"PayOS:{nameof(PayOsOptions.AllowSimulatedOutsideDevelopment)}=true. Use PayOS:Mode={Real} for real payments.");
        }
    }
}
