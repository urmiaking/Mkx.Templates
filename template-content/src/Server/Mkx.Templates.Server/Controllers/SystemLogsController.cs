using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Mkx.Templates.Sdk.Server.Api;
using Mkx.Templates.Sdk.Server.Shared.Authorization;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.DTOs.Logging;
using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Server.Controllers;

[Route(ApiRoutes.Logs.Base)]
[Authorize(Roles = BuiltinRoles.Administrators)]
public sealed class SystemLogsController(ISystemLogService service) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<SystemLogPage>> GetAll([FromQuery] SystemLogFilter filter, CancellationToken cancellationToken)
        => Ok(await service.GetAllAsync(filter, cancellationToken));

    [HttpGet(ApiRoutes.Logs.Get)]
    public async Task<ActionResult<SystemLogDetail>> Get(int id, CancellationToken cancellationToken)
        => await service.GetAsync(id, cancellationToken) is { } detail ? Ok(detail) : NotFound();
}
