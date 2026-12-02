using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Mkx.Templates.Sdk.Server.Shared.Authorization;

namespace Mkx.Templates.Server.Hubs;

[Authorize(Roles = BuiltinRoles.Administrators)]
public sealed class SystemLogHub : Hub;
