using AgriSage.Api.Extensions;
using AgriSage.Application.Features.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Payments;

// F3.24: the owner takes back a cash or bank debt repayment recorded by mistake.
[ApiController]
[Authorize(Roles = ApiRoles.Manage)]
public sealed class DebtPaymentReversalsController(IDebtPaymentReversalService service) : ControllerBase
{
    [HttpPost("api/payments/{id:guid}/reverse")]
    public Task<PaymentResponse> Reverse(Guid id, ReverseDebtPaymentRequest request, CancellationToken token) =>
        service.ReverseAsync(id, request, token);
}
