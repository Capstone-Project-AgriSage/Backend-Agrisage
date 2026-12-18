using AgriSage.Api.Extensions;
using AgriSage.Application.Features.Stores;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgriSage.Api.Features.Stores;

// The active store's details. Read: Admin, Store Owner, Sales Staff (STORE.READ). Update: Admin and Store Owner (STORE.UPDATE).
[ApiController]
[Route("api/store")]
[Authorize(Roles = ApiRoles.Operate)]
public sealed class StoreController(IStoreService service) : ControllerBase
{
    [HttpGet]
    public Task<StoreResponse> Get(CancellationToken cancellationToken) => service.GetAsync(cancellationToken);

    [HttpPut]
    [Authorize(Roles = ApiRoles.Manage)]
    public Task<StoreResponse> Update(StoreRequest request, CancellationToken cancellationToken) => service.UpdateAsync(request, cancellationToken);
}
