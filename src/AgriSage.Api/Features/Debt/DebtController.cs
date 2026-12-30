using AgriSage.Api.Extensions;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Debt;

[ApiController]
[Authorize(Roles = ApiRoles.Operate)]
public sealed class DebtController(IDebtService service, IDebtRolloverService rollovers, IDebtFollowUpService followUps,
    IDebtExtensionService extensions, IDebtStatementService statements) : ControllerBase
{
    // F3.25: opening balance, movements and closing balance of one customer, to print and sign.
    [HttpGet("api/customers/{farmerProfileId:guid}/debt/statement")]
    public Task<DebtStatementResponse> Statement(Guid farmerProfileId, [FromQuery] DebtStatementRequest request, CancellationToken token) =>
        statements.GetAsync(farmerProfileId, request, token);
    // F3.23: reminders made outside the system, logged afterwards (owner and Sale staff; never the Farmer).
    [HttpGet("api/customers/{farmerProfileId:guid}/debt/follow-ups")]
    public Task<PagedResult<DebtFollowUpResponse>> FollowUps(Guid farmerProfileId, [FromQuery] DebtFollowUpListRequest request,
        CancellationToken token) => followUps.ListAsync(farmerProfileId, request, token);
    [HttpPost("api/customers/{farmerProfileId:guid}/debt/follow-ups")]
    public async Task<IActionResult> RecordFollowUp(Guid farmerProfileId, DebtFollowUpRequest request, CancellationToken token)
    {
        var response = await followUps.RecordAsync(farmerProfileId, request, token);
        return StatusCode(StatusCodes.Status201Created, response);
    }
    [HttpGet("api/debt-entries")]
    public Task<PagedResult<DebtEntryListItem>> Entries([FromQuery] DebtEntryListRequest request, CancellationToken token) => service.EntriesAsync(request, token);
    // A2: totals of every entry / customer the list's filters select (paging ignored), for the "Tổng theo bộ lọc" row.
    [HttpGet("api/debt-entries/summary")]
    public Task<DebtEntryListSummary> EntriesSummary([FromQuery] DebtEntryListRequest request, CancellationToken token) =>
        service.EntriesSummaryAsync(request, token);
    [HttpGet("api/debt-accounts/promises")]
    public Task<PromisePage> Promises([FromQuery] DebtPromiseListRequest request, CancellationToken token) =>
        service.PromisesAsync(request, token);
    [HttpGet("api/debt-accounts/summary")]
    public Task<DebtAccountListSummary> AccountsSummary([FromQuery] DebtAccountListRequest request, CancellationToken token) =>
        service.AccountsSummaryAsync(request, token);
    [HttpGet("api/debt-entries/{id:guid}")]
    public Task<DebtEntryResponse> Entry(Guid id, CancellationToken token) => service.EntryAsync(id, token);
    [HttpGet("api/debt-accounts")]
    public Task<PagedResult<DebtAccountListItem>> Accounts([FromQuery] DebtAccountListRequest request, CancellationToken token) => service.AccountsAsync(request, token);
    [HttpGet("api/customers/{farmerProfileId:guid}/debt")]
    public Task<DebtAccountResponse> Account(Guid farmerProfileId, CancellationToken token) => service.AccountAsync(farmerProfileId, token);
    [HttpGet("api/customers/{farmerProfileId:guid}/debt/entries")]
    public Task<PagedResult<DebtEntryListItem>> CustomerEntries(Guid farmerProfileId, [FromQuery] DebtEntryListRequest request, CancellationToken token) =>
        service.EntriesAsync(request with { FarmerProfileId = farmerProfileId }, token);
    [HttpGet("api/customers/{farmerProfileId:guid}/debt/transactions")]
    public Task<PagedResult<DebtTransactionResponse>> Transactions(Guid farmerProfileId, [FromQuery] DebtTransactionListRequest request, CancellationToken token) => service.TransactionsAsync(farmerProfileId, request, token);
    [HttpGet("api/customers/{farmerProfileId:guid}/debt/allocation-preview")]
    public Task<AllocationPreviewResponse> Preview(Guid farmerProfileId, [FromQuery] decimal amount, CancellationToken token,
        [FromQuery] Guid[]? entryIds = null, [FromQuery] decimal[]? parts = null) => service.PreviewAsync(farmerProfileId, amount, token, entryIds, parts);
    [HttpGet("api/debt-entries/{id:guid}/payments")]
    public async Task<IReadOnlyList<PaymentResponse>> Payments(Guid id, CancellationToken token) => (await service.EntryAsync(id, token)).Payments;
    [HttpGet("api/debt-entries/{id:guid}/ledger")]
    public async Task<IReadOnlyList<DebtTransactionResponse>> Ledger(Guid id, CancellationToken token) => (await service.EntryAsync(id, token)).Transactions;
    [HttpGet("api/debt-entries/{id:guid}/prepay-preview")]
    public Task<DebtPrepayPreviewResponse> PrepayPreview(Guid id, [FromQuery] decimal amount, CancellationToken token) => service.PrepayPreviewAsync(id, amount, token);
    [HttpPost("api/debt-entries/{id:guid}/dispute")]
    public Task<DebtEntryResponse> Dispute(Guid id, DebtReasonRequest request, CancellationToken token) => service.ActionAsync(id, "DISPUTE", request.Reason, null, null, token);
    [HttpPost("api/debt-entries/{id:guid}/keep")]
    public Task<DebtEntryResponse> Keep(Guid id, DebtReasonRequest request, CancellationToken token) => service.ActionAsync(id, "KEEP", request.Reason, null, null, token);
    [HttpPost("api/debt-entries/{id:guid}/extension-preview")]
    public Task<DebtExtensionQuote> ExtensionPreview(Guid id, DebtExtensionPreviewRequest request, CancellationToken token) =>
        rollovers.PreviewAsync(id, request, token);
    [HttpPost("api/debt-entries/{id:guid}/change-due-date")]
    [Authorize(Roles = ApiRoles.Manage)]
    public Task<DebtEntryResponse> DueDate(Guid id, DebtDueDateRequest request, CancellationToken token) => service.ChangeDueDateAsync(id, request, token);
    [HttpPost("api/debt-entries/{id:guid}/adjust")]
    [Authorize(Roles = ApiRoles.Manage)]
    public Task<DebtEntryResponse> Adjust(Guid id, DebtAdjustmentRequest request, CancellationToken token) => service.AdjustOnceAsync(id, request with { OperationKey = FinancialOperationKey.Read(Request, request.OperationKey) }, token);
    [HttpPost("api/debt-entries/{id:guid}/waive-interest")]
    [Authorize(Roles = ApiRoles.Manage)]
    public Task<DebtEntryResponse> WaiveInterest(Guid id, DebtAdjustmentRequest request, CancellationToken token) => service.WaiveInterestAsync(id, request with { OperationKey = FinancialOperationKey.Read(Request, request.OperationKey) }, token);
    [HttpPost("api/debt-entries/{id:guid}/reschedule")]
    [Authorize(Roles = ApiRoles.Manage)]
    public Task<DebtEntryResponse> Reschedule(Guid id, DebtRescheduleRequest request, CancellationToken token) => service.RescheduleAsync(id, request, token);
    [HttpPost("api/debt-entries/{id:guid}/cancel")]
    [Authorize(Roles = ApiRoles.Manage)]
    public Task<DebtEntryResponse> Cancel(Guid id, DebtCancelRequest request, CancellationToken token) => service.ActionAsync(id, "CANCEL", request.Reason, null, null, request.ReasonCode, token);
    // F3.14: Sale staff extend while the store policy allows it; then the owner (checked again in the service).
    [HttpPost("api/debt-entries/{id:guid}/rollover")]
    public Task<DebtEntryResponse> Rollover(Guid id, DebtRolloverRequest request, CancellationToken token) => rollovers.RolloverAsync(id, request, token);
    // Farmers' requests to extend a debt; answering "yes" is the rollover (or new due date) itself, "no" is this call.
    [HttpGet("api/debt/extension-requests")]
    public Task<IReadOnlyList<DebtExtensionRequestResponse>> ExtensionRequests([FromQuery] DebtExtensionListRequest request, CancellationToken token) =>
        extensions.ListAsync(request, token);
    [HttpPost("api/debt/extension-requests/{requestId:guid}/reject")]
    public Task<DebtExtensionRequestResponse> RejectExtension(Guid requestId, DebtExtensionRejectRequest request, CancellationToken token) =>
        extensions.RejectAsync(requestId, request, token);
    [HttpPost("api/customers/{farmerProfileId:guid}/debt/manual-entries")]
    [Authorize(Roles = ApiRoles.Manage)]
    public async Task<IActionResult> Manual(Guid farmerProfileId, ManualDebtEntryRequest request, CancellationToken token)
    {
        var response = await service.ManualAsync(farmerProfileId, request with { OperationKey = FinancialOperationKey.Read(Request, request.OperationKey) }, token);
        return CreatedAtAction(nameof(Entry), new { id = response.Id }, response);
    }
    [HttpGet("api/debt-entries/dashboard")]
    [Authorize(Roles = ApiRoles.Manage)]
    public Task<DebtDashboardResponse> Dashboard(CancellationToken token) => service.DashboardAsync(token);
}
