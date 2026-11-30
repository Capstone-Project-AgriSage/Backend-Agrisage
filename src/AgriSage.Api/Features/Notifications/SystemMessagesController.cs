using AgriSage.Api.Extensions;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Notifications;

// "Tin nhắn hệ thống": the SMS the simulated provider sent (codes included), for the Admin only (SYSTEM_MESSAGES.READ,
// AUTH_NOTIFICATIONS_OPERATIONS.md).
[ApiController, Route("api/admin/system-messages"), Authorize(Roles = ApiRoles.Admin)]
public sealed class SystemMessagesController(ISystemMessageService messages) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<SystemMessageResponse>> List([FromQuery] SystemMessageListRequest request, CancellationToken token) =>
        messages.ListAsync(request, token);
}
