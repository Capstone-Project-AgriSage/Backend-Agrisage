using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Notifications;

// Reads the simulated SMS kept in simulated_sms_messages, newest first, for the Admin page "Tin nhắn hệ thống".
public sealed class SystemMessageService(IAgriSageDbContext context) : ISystemMessageService
{
    public async Task<PagedResult<SystemMessageResponse>> ListAsync(SystemMessageListRequest request, CancellationToken cancellationToken)
    {
        var query = context.SimulatedSmsEntries.AsNoTracking();

        var phone = new string((request.Phone ?? string.Empty).Where(char.IsDigit).ToArray());
        if (phone.Length > 0)
        {
            query = query.Where(m => m.Destination.Contains(phone));
        }

        var total = await query.LongCountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(m => m.SentAt)
            .ThenByDescending(m => m.Id)
            .Skip(request.Skip)
            .Take(request.PageSize)
            .Select(m => new SystemMessageResponse(m.Id, m.SentAt, m.Destination, m.Purpose, m.Code, m.Text))
            .ToListAsync(cancellationToken);

        return new PagedResult<SystemMessageResponse>(items, request.Page, request.PageSize, total);
    }
}
