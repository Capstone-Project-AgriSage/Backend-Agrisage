using AgriSage.Application.Features.Exchanges;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Auth.Services;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Notifications;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Payments;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgriSage.Infrastructure.BackgroundJobs;

// Scheduling/transport only. Every use case runs in a fresh scope with an anonymous system actor.
public sealed class OperationsWorker(IServiceScopeFactory scopes, IOptions<BackgroundJobOptions> options,
    TimeProvider time, ILogger<OperationsWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value;
        if (!o.Enabled) return;
        var next = new Dictionary<BackgroundTask, DateTimeOffset>();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(o.PollSeconds), time);
        while (!stoppingToken.IsCancellationRequested)
        {
            foreach (var task in Enum.GetValues<BackgroundTask>().Where(t => t != BackgroundTask.Notifications))
            {
                if (stoppingToken.IsCancellationRequested) return;
                if (!Enabled(task, o) || next.GetValueOrDefault(task) > time.GetUtcNow()) continue;
                try
                {
                    using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    budget.CancelAfter(TimeSpan.FromSeconds(o.JobTimeoutSeconds));
                    await using var scope = scopes.CreateAsyncScope();
                    await using var lease = await scope.ServiceProvider.GetRequiredService<IBackgroundJobLock>().TryAcquireAsync(task, budget.Token);
                    if (lease is not null) await RunAsync(task, o, budget.Token);
                }
                // Scope/provider disposal may surface as ObjectDisposedException while the host is stopping.
                // Do not retry or write to providers whose own shutdown may already have started.
                catch (Exception) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception e) { logger.LogWarning("Background task {Task} failed ({ErrorType}); it will retry.", task, e.GetType().Name); }
                next[task] = time.GetUtcNow().AddSeconds(Interval(task, o));
            }
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) return; }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }

    private async Task RunAsync(BackgroundTask task, BackgroundJobOptions o, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        switch (task)
        {
            case BackgroundTask.ExpireLots:
                await services.GetRequiredService<IInventoryService>().ExpireDueLotsAsync(token); break;
            case BackgroundTask.DebtReminders:
                await services.GetRequiredService<OperationalAlertsService>().DebtRemindersAsync(o.BatchSize, token, o.DebtSummaryBatch); break;
            case BackgroundTask.DebtSms:
                await services.GetRequiredService<DebtSmsDeliveryService>().DeliverAsync(o.BatchSize, token); break;
            case BackgroundTask.InventoryAlerts:
                await services.GetRequiredService<OperationalAlertsService>().InventoryAlertsAsync(o.BatchSize, o.ExpiryWarningDays, token); break;
            case BackgroundTask.ExpireAuthentication:
                await services.GetRequiredService<AuthMaintenanceService>().ExpireAsync(o.BatchSize, token); break;
            case BackgroundTask.SeasonalSuggestions:
                await services.GetRequiredService<SeasonalSuggestionReminder>().RemindAsync(token); break;
            case BackgroundTask.ExpireUnpaidOrders:
                var orders = await services.GetRequiredService<UnpaidOrderExpiryService>().DueAsync(o.BatchSize, token);
                foreach (var id in orders)
                {
                    try
                    {
                        await using var order = scopes.CreateAsyncScope();
                        await order.ServiceProvider.GetRequiredService<UnpaidOrderExpiryService>().ExpireAsync(id, token);
                    }
                    catch (Exception) when (token.IsCancellationRequested) { throw; }
                    catch (Exception e) { logger.LogWarning("Unpaid order {OrderId} could not be cancelled ({ErrorType}); it will retry.", id, e.GetType().Name); }
                }
                break;
            case BackgroundTask.ExpireUnpaidExchanges:
                await services.GetRequiredService<ExchangePaymentExpiryService>().RemindAsync(o.BatchSize, token);
                var exchanges = await services.GetRequiredService<ExchangePaymentExpiryService>().DueAsync(o.BatchSize, token);
                foreach (var id in exchanges)
                {
                    try
                    {
                        await using var exchange = scopes.CreateAsyncScope();
                        await exchange.ServiceProvider.GetRequiredService<ExchangePaymentExpiryService>().ExpireAsync(id, token);
                    }
                    catch (Exception) when (token.IsCancellationRequested) { throw; }
                    catch (Exception e) { logger.LogWarning("Unpaid exchange {ExchangeId} could not be cancelled ({ErrorType}); it will retry.", id, e.GetType().Name); }
                }
                break;
            case BackgroundTask.DebtInterest:
                foreach (var id in await services.GetRequiredService<DebtInterestJob>().DueAccountsAsync(token))
                {
                    try
                    {
                        await using var account = scopes.CreateAsyncScope();
                        await account.ServiceProvider.GetRequiredService<DebtInterestJob>().AccrueAsync(id, token);
                    }
                    catch (Exception) when (token.IsCancellationRequested) { throw; }
                    catch (Exception e) { logger.LogWarning("Interest of debt account {AccountId} could not be updated ({ErrorType}); it will retry.", id, e.GetType().Name); }
                }
                break;
            case BackgroundTask.ReconcilePayments:
                var payments = await services.GetRequiredService<PaymentReconciliationService>().PendingAsync(o.BatchSize, token);
                foreach (var id in payments)
                {
                    try
                    {
                        await using (var attempt = scopes.CreateAsyncScope())
                            if (!await attempt.ServiceProvider.GetRequiredService<PaymentReconciliationService>().RecordAttemptAsync(id, token)) continue;
                        await using var payment = scopes.CreateAsyncScope();
                        await payment.ServiceProvider.GetRequiredService<PaymentReconciliationService>().ReconcileAsync(id, token);
                    }
                    catch (Exception) when (token.IsCancellationRequested) { throw; }
                    catch (Exception e) { logger.LogWarning("Payment {PaymentId} reconciliation failed ({ErrorType}); it will retry.", id, e.GetType().Name); }
                }
                var recoverable = await services.GetRequiredService<PaidOrderRecovery>().CandidatesAsync(o.BatchSize, token);
                foreach (var id in recoverable)
                {
                    await using var recovery = scopes.CreateAsyncScope();
                    await recovery.ServiceProvider.GetRequiredService<PaidOrderRecovery>().TryConfirmAsync(id, token);
                }
                break;
        }
    }
    private static bool Enabled(BackgroundTask task, BackgroundJobOptions o) => task switch
    {
        BackgroundTask.ExpireLots => o.ExpireLots, BackgroundTask.DebtReminders => o.DebtReminders,
        BackgroundTask.InventoryAlerts => o.InventoryAlerts, BackgroundTask.ReconcilePayments => o.ReconcilePayments,
        BackgroundTask.ExpireAuthentication => o.ExpireAuthentication, BackgroundTask.DebtSms => o.DebtSms,
        BackgroundTask.SeasonalSuggestions => o.SeasonalSuggestions,
        BackgroundTask.ExpireUnpaidOrders => o.ExpireUnpaidOrders,
        BackgroundTask.ExpireUnpaidExchanges => o.ExpireUnpaidExchanges, BackgroundTask.DebtInterest => o.DebtInterest, _ => true
    };
    private static int Interval(BackgroundTask task, BackgroundJobOptions o) => task switch
    {
        BackgroundTask.Notifications or BackgroundTask.DebtSms => o.NotificationSeconds, BackgroundTask.ExpireLots => o.ExpireLotsSeconds,
        BackgroundTask.ReconcilePayments => o.PaymentSeconds, BackgroundTask.ExpireAuthentication => o.AuthenticationSeconds,
        _ => o.AlertSeconds
    };
}
