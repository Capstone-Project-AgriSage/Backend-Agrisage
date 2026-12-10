using AgriSage.Application.Features.Permissions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AgriSage.Api.Authorization;

public sealed class PermissionFilter(IPermissionEvaluator permissions) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.ActionDescriptor is not ControllerActionDescriptor action || PermissionEndpointMap.IsException(action)) return;
        if (context.HttpContext.User.Identity?.IsAuthenticated != true) { context.Result = new ChallengeResult(); return; }
        var code = PermissionEndpointMap.CodeFor(action);
        var allowed = code is not null && await permissions.HasAsync(code, context.HttpContext.RequestAborted);
        // Returns and exchanges share the farmer's evidence-photo upload.
        if (!allowed && action.ControllerName == "Files" && action.ActionName == "UploadReturnEvidence")
            allowed = await permissions.HasAsync("MY_EXCHANGES.CREATE", context.HttpContext.RequestAborted);
        if (!allowed) context.Result = new ForbidResult();
    }
}
