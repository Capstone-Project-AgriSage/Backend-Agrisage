using AgriSage.Api.Extensions;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Debt;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Debt;

[ApiController]
[Authorize(Roles = ApiRoles.Farmer)]
public sealed class MeDebtController(IDebtService service, IDebtExtensionService extensions, IDebtStatementService statements) : ControllerBase
{
    [HttpGet("api/me/debt/statement")]
    public async Task<DebtStatementResponse> Statement([FromQuery] DebtStatementRequest request, CancellationToken token) =>
        await statements.GetAsync(await service.OwnCustomerAsync(token), request, token);
    [HttpGet("api/me/debt")]
    public async Task<DebtAccountResponse> Account(CancellationToken token) => await service.AccountAsync(await service.OwnCustomerAsync(token), token);
    [HttpGet("api/me/debt-entries")]
    public async Task<PagedResult<DebtEntryListItem>> Entries([FromQuery] DebtEntryListRequest request, CancellationToken token) =>
        await service.OwnEntriesAsync(request, token);
    [HttpGet("api/me/debt-entries/{id:guid}")]
    public async Task<DebtEntryResponse> Entry(Guid id, CancellationToken token)
    {
        await service.RequireOwnedEntryAsync(id, await service.OwnCustomerAsync(token), token);
        return await service.EntryAsync(id, token);
    }
    [HttpPost("api/me/debt-entries/{id:guid}/dispute")]
    public Task<DebtEntryResponse> Dispute(Guid id, DebtReasonRequest request, CancellationToken token) => service.DisputeOwnAsync(id, request.Reason, token);
    // The Farmer asks the store to extend a debt; the store answers (extends it, or rejects with a note).
    [HttpPost("api/me/debt-entries/{id:guid}/extension-requests")]
    public async Task<IActionResult> RequestExtension(Guid id, DebtExtensionRequestInput request, CancellationToken token) =>
        StatusCode(StatusCodes.Status201Created, await extensions.RequestOwnAsync(id, request, token));
    [HttpGet("api/me/debt/extension-requests")]
    public Task<IReadOnlyList<DebtExtensionRequestResponse>> MyExtensionRequests([FromQuery] DebtExtensionListRequest request, CancellationToken token) =>
        extensions.ListOwnAsync(request, token);
    [HttpGet("api/me/debt-entries/{id:guid}/prepay-preview")]
    public async Task<DebtPrepayPreviewResponse> PrepayPreview(Guid id, [FromQuery] decimal amount, CancellationToken token)
    {
        await service.RequireOwnedEntryAsync(id, await service.OwnCustomerAsync(token), token);
        return await service.PrepayPreviewAsync(id, amount, token);
    }
    [HttpGet("api/me/debt/allocation-preview")]
    public async Task<AllocationPreviewResponse> Preview([FromQuery] decimal amount, CancellationToken token,
        [FromQuery] Guid[]? entryIds = null, [FromQuery] decimal[]? parts = null) =>
        await service.PreviewAsync(await service.OwnCustomerAsync(token), amount, token, entryIds, parts);
}
