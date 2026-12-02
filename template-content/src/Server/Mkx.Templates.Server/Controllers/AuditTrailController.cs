using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Mkx.Templates.Sdk.Server.Api;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.Authorization;
using Mkx.Templates.Shared.DTOs.Auditing;
using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Server.Controllers;

[Route(ApiRoutes.AuditTrail.Base)]
[Authorize(Policy = AppPolicies.AuditTrail.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuditTrailController(IAuditTrailService service) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] AuditFilter filter, CancellationToken cancellationToken)
        => Ok(await service.GetAllAsync(filter, cancellationToken));

    [HttpGet(ApiRoutes.AuditTrail.Window)]
    public async Task<IActionResult> GetWindow([FromQuery] AuditFilter filter, CancellationToken cancellationToken)
        => Ok(await service.GetWindowAsync(filter, cancellationToken));

    [HttpGet(ApiRoutes.AuditTrail.Get)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
        => Ok(await service.GetAsync(id, cancellationToken));
}
