using AgriSage.Api.Extensions;
using AgriSage.Application.Features.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Payments;

[ApiController]
[Authorize(Roles = ApiRoles.Operate)]
public sealed class BankDebtPaymentsController(IBankDebtPaymentService service) : ControllerBase
{
    [HttpPost("api/payments/bank-transfer")]
    public async Task<IActionResult> Record(BankDebtPaymentRequest request, CancellationToken token)
    {
        if (request.ExpectedVersion is null)
            return BadRequest(new { message = "Vui lòng tải lại sổ nợ trước khi ghi chuyển khoản." });
        var response = await service.RecordAsync(request with { OperationKey = FinancialOperationKey.Read(Request, request.OperationKey) }, token);
        return Created($"/api/payments/{response.Id}", response);
    }
    [HttpPost("api/payments/{id:guid}/confirm")]
    [Authorize(Roles = ApiRoles.Manage)]
    public Task<PaymentResponse> Confirm(Guid id, CancellationToken token, [FromQuery] string? bankTransactionCode = null,
        [FromQuery] long? expectedVersion = null) => service.ConfirmAsync(id, token, bankTransactionCode,
            expectedVersion ?? throw new AgriSage.Application.Common.Exceptions.BusinessRuleException("Cần kiểm tra phân bổ trước khi xác nhận."));
    [HttpPost("api/payments/{id:guid}/reject")]
    [Authorize(Roles = ApiRoles.Manage)]
    public Task<PaymentResponse> Reject(Guid id, RejectDebtPaymentRequest request, CancellationToken token) => service.RejectAsync(id, request, token);
}
