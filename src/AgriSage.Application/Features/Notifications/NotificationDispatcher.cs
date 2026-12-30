using System.Text.Json;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Audit.Entities;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Payments.Enums;
using AgriSage.Domain.Features.Stores.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Notifications;

public sealed class NotificationDispatcher(IAgriSageDbContext context, INotificationOutboxLock locks,
    NotificationWriter writer, IDateTimeProvider clock)
{
    public Task<List<Guid>> DueAsync(int batchSize, CancellationToken token) => context.NotificationOutbox.AsNoTracking()
        .Where(e => e.ProcessedAt == null && e.AvailableAt <= clock.UtcNow).OrderBy(e => e.AvailableAt).ThenBy(e => e.Id)
        .Take(batchSize).Select(e => e.Id).ToListAsync(token);

    public async Task DispatchAsync(Guid id, CancellationToken token)
    {
        await using var tx = await context.BeginTransactionAsync(token);
        await locks.LockAsync(id, token);
        var item = await context.NotificationOutbox.SingleOrDefaultAsync(e => e.Id == id, token);
        if (item is null || item.ProcessedAt is not null || item.AvailableAt > clock.UtcNow) return;
        var log = await context.AuditLogs.AsNoTracking().SingleAsync(a => a.Id == item.AuditLogId, token);
        var subject = await SubjectAsync(log, token);
        var recipients = subject is null ? [] : await RecipientsAsync(log, subject, token);
        var facts = subject is null || recipients.Count == 0 ? null : await FactsAsync(log, subject, token);
        var description = BusinessNotificationPolicy.Describe(log.Action, log.NewValues, subject?.DebtPayment == true, facts);
        if (log.EntityId is { } entityId && subject is not null)
            await writer.AddAsync(recipients, description.Type, description.Title, description.Message,
                $"audit:{log.Id:N}", log.EntityType, entityId, token, subject.OrderId);
        item.Complete(clock.UtcNow);
        await context.SaveChangesAsync(token);
        await tx.CommitAsync(token);
    }

    // Must be called in a fresh DI scope after a failed dispatch transaction has rolled back.
    public async Task RetryAsync(Guid id, CancellationToken token)
    {
        await using var tx = await context.BeginTransactionAsync(token);
        await locks.LockAsync(id, token);
        var item = await context.NotificationOutbox.SingleOrDefaultAsync(e => e.Id == id, token);
        if (item is not null && item.ProcessedAt is null)
        {
            item.Retry(clock.UtcNow, "DISPATCH_FAILED");
            await context.SaveChangesAsync(token);
            await tx.CommitAsync(token);
        }
    }

    private sealed record Subject(Guid? FarmerId, Guid? OrderId, bool DebtPayment = false, bool FarmerCheckout = false, Guid? AuthorId = null);

    private async Task<Subject?> SubjectAsync(AuditLog log, CancellationToken token)
    {
        if (log.EntityId is not { } id || log.StoreId is not { } storeId) return null;
        switch (log.EntityType)
        {
            case "PURCHASE_PLAN":
                return await context.PurchasePlans.AsNoTracking().Where(p => p.Id == id && p.StoreId == storeId)
                    .Select(p => new Subject(null, null, false, false, p.CreatedBy)).SingleOrDefaultAsync(token);
            case "GOODS_RECEIPT":
                return await context.GoodsReceipts.AsNoTracking().Where(r => r.Id == id && r.StoreId == storeId)
                    .Select(r => new Subject(null, null, false, false, r.CreatedBy ?? r.ReceivedBy)).SingleOrDefaultAsync(token);
            case "ORDER":
                return await context.Orders.AsNoTracking().Where(o => o.Id == id && o.StoreId == storeId)
                    .Select(o => new Subject(o.FarmerProfileId, o.Id, false, o.FarmerProfileId != null
                        && (o.Source == OrderSource.FarmerWeb || o.Source == OrderSource.FarmerMobile))).SingleOrDefaultAsync(token);
            case "PAYMENT":
                return await context.Payments.AsNoTracking().Where(p => p.Id == id && p.StoreId == storeId)
                    .Select(p => new Subject(p.PayerFarmerProfileId, p.OrderId, p.PaymentContext == PaymentContext.DebtRepayment, false))
                    .SingleOrDefaultAsync(token);
            case "DELIVERY":
                return await (from d in context.Deliveries.AsNoTracking()
                              join o in context.Orders.AsNoTracking() on d.OrderId equals o.Id
                              where d.Id == id && d.StoreId == storeId && o.StoreId == storeId
                              select new Subject(o.FarmerProfileId, o.Id, false, false)).SingleOrDefaultAsync(token);
            case "CREDIT_PROFILE":
                return await context.FarmerCreditProfiles.AsNoTracking().Where(p => p.Id == id && p.StoreId == storeId)
                    .Select(p => new Subject(p.FarmerProfileId, null, false, false)).SingleOrDefaultAsync(token);
            case "DEBT_ENTRY":
                return await (from e in context.DebtEntries.AsNoTracking()
                              join a in context.DebtAccounts.AsNoTracking() on e.DebtAccountId equals a.Id
                              where e.Id == id && a.StoreId == storeId
                              select new Subject(a.FarmerProfileId, e.OrderId, false, false)).SingleOrDefaultAsync(token);
            case "SALES_RETURN":
                return await context.SalesReturns.AsNoTracking().Where(r => r.Id == id && r.StoreId == storeId)
                    .Select(r => new Subject(r.FarmerProfileId, r.OrderId, false, false)).SingleOrDefaultAsync(token);
            case "REFUND":
                var refund = await context.Refunds.AsNoTracking().Where(r => r.Id == id && r.StoreId == storeId)
                    .Select(r => new { r.OrderId, r.SalesReturnId }).SingleOrDefaultAsync(token);
                if (refund?.OrderId is { } orderId)
                    return await context.Orders.AsNoTracking().Where(o => o.Id == orderId && o.StoreId == storeId)
                        .Select(o => new Subject(o.FarmerProfileId, o.Id, false, false)).SingleOrDefaultAsync(token);
                if (refund?.SalesReturnId is { } returnId)
                    return await context.SalesReturns.AsNoTracking().Where(r => r.Id == returnId && r.StoreId == storeId)
                        .Select(r => new Subject(r.FarmerProfileId, r.OrderId, false, false)).SingleOrDefaultAsync(token);
                return null;
            default: return null;
        }
    }

    // Figures for the debt, payment and credit-limit texts: amounts and dates from the audit snapshot of the event, numbers
    // and names from rows that do not change afterwards. Null for every other action (generic text).
    private async Task<NotificationFacts?> FactsAsync(AuditLog log, Subject subject, CancellationToken token)
    {
        if (log.EntityId is not { } id) return null;
        var values = Snapshot(log.NewValues);
        var before = Snapshot(log.OldValues);
        Task<string?> OrderNumberAsync() => subject.OrderId is { } orderId
            ? context.Orders.AsNoTracking().Where(o => o.Id == orderId).Select(o => (string?)o.OrderNumber).SingleOrDefaultAsync(token)
            : Task.FromResult<string?>(null);
        switch (log.EntityType)
        {
            case "DEBT_ENTRY" when log.Action.StartsWith("DEBT_", StringComparison.Ordinal):
                var orderNumber = await OrderNumberAsync();
                var entry = await (from e in context.DebtEntries.AsNoTracking()
                                   join a in context.DebtAccounts.AsNoTracking() on e.DebtAccountId equals a.Id
                                   join f in context.FarmerProfiles.AsNoTracking() on a.FarmerProfileId equals f.Id
                                   where e.Id == id
                                   select new { e.EntryNumber, f.User.FullName }).SingleOrDefaultAsync(token);
                return new NotificationFacts(entry?.EntryNumber, orderNumber,
                    Amount: Decimal(values, "originalAmount") ?? Decimal(values, "amount"), DueDate: Date(values, "dueDate") ?? Date(values, "firstDueDate"),
                    Outstanding: Decimal(values, "outstandingAmount"), FarmerName: entry?.FullName, Reason: log.Reason,
                    Months: Decimal(values, "months") is { } m ? (int)m : null,
                    ChargeInterest: values is { } r && r.TryGetProperty("chargeInterest", out var charge)
                        && charge.ValueKind is JsonValueKind.True or JsonValueKind.False ? charge.GetBoolean() : null);
            // A credit plan's debt (2026-12-15) is recorded once for the order: all its payments, the first due date.
            case "ORDER" when log.Action == "DEBT_CREATED":
                var entries = values is { } v && v.TryGetProperty("entryNumbers", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String).Select(n => n.GetString()!).ToList() : [];
                return new NotificationFacts(entries.Count == 1 ? entries[0] : null, await OrderNumberAsync(),
                    Amount: Decimal(values, "originalAmount"), DueDate: Date(values, "firstDueDate"), Installments: entries.Count);
            case "PAYMENT" when log.Action is "PAYMENT_RECEIVED" or "DEBT_PAYMENT_CONFIRMED" or "DEBT_PAYMENT_REJECTED" or "PAYMENT_REVERSED":
                var payment = await context.Payments.AsNoTracking().Where(p => p.Id == id)
                    .Select(p => new
                    {
                        p.Amount,
                        p.PaymentNumber,
                        Payer = context.FarmerProfiles.Where(f => f.Id == p.PayerFarmerProfileId).Select(f => f.User.FullName).FirstOrDefault(),
                    })
                    .SingleOrDefaultAsync(token);
                return payment is null ? null
                    : new NotificationFacts(OrderNumber: await OrderNumberAsync(), Amount: payment.Amount, FarmerName: payment.Payer,
                        Reason: log.Action is "PAYMENT_REVERSED" or "DEBT_PAYMENT_REJECTED" ? log.Reason : null, PaymentNumber: payment.PaymentNumber);
            case "CREDIT_PROFILE" when log.Action == "CUSTOMER_CREDIT_LIMIT_CHANGED":
                var name = await context.FarmerCreditProfiles.AsNoTracking().Where(p => p.Id == id)
                    .Select(p => p.FarmerProfile.User.FullName).SingleOrDefaultAsync(token);
                return new NotificationFacts(FarmerName: name, CreditLimit: Decimal(values, "creditLimit"),
                    PreviousCreditLimit: Decimal(before, "creditLimit"));
            default:
                return null;
        }
    }

    private static JsonElement? Snapshot(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var element = JsonSerializer.Deserialize<JsonElement>(json);
            return element.ValueKind == JsonValueKind.Object ? element : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static decimal? Decimal(JsonElement? values, string name) =>
        values is { } v && v.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var d) ? d : null;

    private static DateOnly? Date(JsonElement? values, string name) =>
        values is { } v && v.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            && DateOnly.TryParse(p.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;

    private async Task<List<Guid>> RecipientsAsync(AuditLog log, Subject subject, CancellationToken token)
    {
        var storeId = log.StoreId!.Value;
        if (log.EntityType is "PURCHASE_PLAN" or "GOODS_RECEIPT")
        {
            var readPermission = log.EntityType == "PURCHASE_PLAN" ? "REPLENISHMENT.READ" : "GOODS_RECEIPTS.READ";
            var readers = await NotificationRecipients.WithPermissionAsync(context, storeId, readPermission, token);
            if (log.Action is "PURCHASE_PLAN_SUBMITTED" or "GOODS_RECEIPT_SUBMITTED")
            {
                var owners = await NotificationRecipients.StaffAsync(context, storeId, token, RoleCode.StoreOwner);
                var reviewers = await NotificationRecipients.WithPermissionAsync(context, storeId, "GOODS_RECEIPTS.CONFIRM", token);
                return owners.Intersect(reviewers).Intersect(readers).ToList();
            }
            return readers.Where(user => user == subject.AuthorId && user != log.ActorUserId).ToList();
        }

        // Only Farmer checkout notifies the store team; counter sales do not create these alerts.
        if (log.Action == "ORDER_PLACED" && (log.EntityType != "ORDER" || !subject.FarmerCheckout)) return [];
        // The staff member alone, from the snapshot of the event (a later reassignment cannot notify the wrong employee).
        if (log.Action is "DELIVERY_ASSIGNED" or "RETURN_PICKUP_ASSIGNED" or "RETURN_PICKUP_CANCELLED")
        {
            // Use the assignment snapshot, so a later reassignment cannot notify the wrong employee.
            var values = log.NewValues is null ? default : JsonSerializer.Deserialize<JsonElement>(log.NewValues);
            if (values.ValueKind != JsonValueKind.Object || !values.TryGetProperty("assignedToMemberId", out var member)
                || !member.TryGetGuid(out var memberId)) return [];
            return await context.StoreMembers.AsNoTracking().Where(m => m.Id == memberId && m.StoreId == storeId
                && m.Status == StoreMemberStatus.Active && m.User.Status == UserStatus.Active
                && m.User.Role.IsActive && m.User.Role.DeletedAt == null).Select(m => m.UserId).ToListAsync(token);
        }

        var owner = log.Action is "ORDER_PLACED" or "ORDER_CREATED" or "COUNTER_SALE_COMPLETED" or "ORDER_CANCELLED"
            or "ORDER_ITEM_REMAINING_CANCELLED" or "RETURN_REQUESTED" or "REFUND_PENDING"
            or "CUSTOMER_CREDIT_LIMIT_CHANGED" or "DEBT_DISPUTE" or "DEBT_EXTENSION_REQUESTED"
            or "RETURN_PICKUP_COMPLETED" or "RETURN_PICKUP_FAILED" or "ORDER_CONFIRMATION_RETRY_REQUIRED" or "PAYMENT_NEEDS_REVIEW" or "DELIVERY_FOLLOW_UP_REQUIRED"
            || (subject.DebtPayment && log.Action is ("PAYMENT_RECEIVED" or "DEBT_PAYMENT_CONFIRMED"));
        var sales = log.Action is "ORDER_PLACED" or "ORDER_CREATED" or "COUNTER_SALE_COMPLETED" or "ORDER_CANCELLED" or "ORDER_CONFIRMED"
            or "ORDER_ITEM_REMAINING_CANCELLED"
            or "ORDER_PREPARING_STARTED" or "ORDER_MARKED_READY" or "ORDER_PICKED_UP"
            or "PAYMENT_RECEIVED" or "DEBT_PAYMENT_CONFIRMED" or "PAYMENT_FAILED" or "DEBT_PAYMENT_REJECTED" or "PAYMENT_REVERSED"
            or "RETURN_REQUESTED" or "REFUND_PENDING" or "DELIVERY_CREATED" or "DELIVERY_DISPATCHED"
            or "DELIVERY_ATTEMPT_COMPLETED" or "DELIVERY_CANCELLED" or "DEBT_DISPUTE" or "DEBT_EXTENSION_REQUESTED"
            or "RETURN_PICKUP_COMPLETED" or "RETURN_PICKUP_FAILED" or "ORDER_CONFIRMATION_RETRY_REQUIRED" or "PAYMENT_NEEDS_REVIEW" or "DELIVERY_INCIDENT_REPORTED"
            or "DELIVERY_FOLLOW_UP_REQUIRED";
        List<RoleCode> roles = [];
        if (owner) roles.Add(RoleCode.StoreOwner);
        if (sales) roles.Add(RoleCode.SalesStaff);
        var recipients = roles.Count == 0 ? [] : await NotificationRecipients.StaffAsync(context, storeId, token, [.. roles]);
        if (subject.FarmerId is { } farmerId && log.Action is not ("ORDER_PLACED" or "ORDER_CREATED" or "DELIVERY_CREATED" or "RETURN_REQUESTED" or "REFUND_PENDING" or "DEBT_DISPUTE" or "DEBT_EXTENSION_REQUESTED"
                or "ORDER_CONFIRMATION_RETRY_REQUIRED" or "PAYMENT_NEEDS_REVIEW" or "DELIVERY_INCIDENT_REPORTED" or "DELIVERY_FOLLOW_UP_REQUIRED"))
            recipients.AddRange(await context.FarmerProfiles.AsNoTracking().Where(f => f.Id == farmerId)
                .Select(f => f.UserId).ToListAsync(token));
        return recipients;
    }
}
