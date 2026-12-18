using AgriSage.Api.Extensions;
using AgriSage.Application.Features.Credit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Customers;

// The plans a customer may choose for a credit purchase of an amount, with their payments. Reads only.
[ApiController]
[Authorize(Roles = ApiRoles.Operate)]
public sealed class CreditPlansController(ICreditPlanService service) : ControllerBase
{
    [HttpPost("api/customers/{farmerProfileId:guid}/credit-plans/quote")]
    public Task<CreditPlanQuote> Quote(Guid farmerProfileId, CreditPlanQuoteRequest request, CancellationToken token) =>
        service.QuoteAsync(farmerProfileId, request.Amount, token);
}

[ApiController]
[Authorize(Roles = ApiRoles.Farmer)]
public sealed class MeCreditPlansController(ICreditPlanService service) : ControllerBase
{
    [HttpPost("api/me/credit-plans/quote")]
    public Task<CreditPlanQuote> Quote(CreditPlanQuoteRequest request, CancellationToken token) =>
        service.QuoteOwnAsync(request.Amount, token);
}
