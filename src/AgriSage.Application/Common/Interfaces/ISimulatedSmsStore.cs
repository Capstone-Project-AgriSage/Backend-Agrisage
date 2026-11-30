namespace AgriSage.Application.Common.Interfaces;

// Keeps every message the simulated SMS provider "sent" (DATABASE_DESIGN §35.27) so the Admin can read it on a server
// without real SMS. Written in its own unit of work; a failure is logged and never fails the send.
public interface ISimulatedSmsStore
{
    Task SaveAsync(SimulatedSmsMessage message, CancellationToken cancellationToken);
}
