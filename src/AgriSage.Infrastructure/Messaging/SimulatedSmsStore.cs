using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Notifications.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgriSage.Infrastructure.Messaging;

// Writes each simulated SMS to simulated_sms_messages (DATABASE_DESIGN §35.27) in its own scope and DbContext: the message
// was "sent" whatever later happens to the request's own transaction. A failure is logged without the code and never
// fails the send.
internal sealed class SimulatedSmsStore(IServiceScopeFactory scopes, ILogger<SimulatedSmsStore> logger) : ISimulatedSmsStore
{
    public async Task SaveAsync(SimulatedSmsMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<IAgriSageDbContext>();
            context.SimulatedSmsEntries.Add(new SimulatedSmsEntry(
                message.Destination, message.Purpose, message.Code, message.Text, message.At));
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "A simulated SMS ({Purpose}) could not be kept for the Admin page.", message.Purpose);
        }
    }
}
