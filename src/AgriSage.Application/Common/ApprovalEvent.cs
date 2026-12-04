using AgriSage.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Common;

public sealed record ApprovalEvent(string Action, DateTimeOffset OccurredAt, string? ActorName, string? Reason)
{
    internal static async Task<IReadOnlyList<ApprovalEvent>> ReadAsync(IAgriSageDbContext context, Guid storeId,
        Guid entityId, string entityType, CancellationToken token, params string[] actions) =>
        await context.AuditLogs.AsNoTracking()
            .Where(log => log.StoreId == storeId && log.EntityId == entityId && log.EntityType == entityType &&
                actions.Contains(log.Action))
            .OrderBy(log => log.OccurredAt).ThenBy(log => log.Id)
            .Select(log => new ApprovalEvent(log.Action, log.OccurredAt,
                context.Users.IgnoreQueryFilters().Where(user => user.Id == log.ActorUserId)
                    .Select(user => user.FullName).FirstOrDefault(), log.Reason))
            .ToListAsync(token);
}
