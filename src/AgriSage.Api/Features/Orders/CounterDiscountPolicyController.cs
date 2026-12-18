using AgriSage.Api.Extensions;
using AgriSage.Application.Features.Orders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Orders;

[ApiController]
[Route("api/counter-sales/discount-policy")]
[Authorize(Roles = ApiRoles.Operate)]
public sealed class CounterDiscountPolicyController(CounterDiscountPolicy policy) : ControllerBase
{
    [HttpGet]
    public Task<CounterDiscountPolicyView> Get(CancellationToken token) => policy.GetAsync(token);
    [HttpPut]
    [Authorize(Roles = "STORE_OWNER")]
    public Task<CounterDiscountPolicyView> Update(UpdateCounterDiscountPolicy request, CancellationToken token) => policy.UpdateAsync(request, token);
}
