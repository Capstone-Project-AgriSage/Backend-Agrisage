using AgriSage.Api.Extensions;
using AgriSage.Application.Features.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Payments;

[ApiController]
[Authorize(Roles = ApiRoles.Manage)]
public sealed class DebtReceiptReversalsController(DebtReceiptReversals service) : ControllerBase
{
    [HttpGet("api/payments/{id:guid}/debt-reversal-preview")]
    public Task<ReverseDebtReceiptPreview> Preview(Guid id, CancellationToken token) => service.PreviewAsync(id, token);

    [HttpPost("api/payments/{id:guid}/debt-reversals")]
    public Task<PaymentResponse> Reverse(Guid id, ReverseDebtReceiptRequest request, CancellationToken token) =>
        service.ReverseAsync(id, request with { OperationKey = FinancialOperationKey.Read(Request, request.OperationKey) }, token);
}
