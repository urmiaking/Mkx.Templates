using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Mkx.Templates.Shared.Authorization;

namespace Mkx.Templates.Server.Hubs;

[Authorize(Policy = AppPolicies.AuditTrail.View)]
public sealed class AuditTrailHub : Hub;
