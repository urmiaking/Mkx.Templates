using Mkx.Templates.Sdk.Server.Shared.Authorization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Routing;
using Mkx.Templates.Shared.Authorization;
using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Client.Layout.Components;

internal sealed record SettingsDestination(
    string Group, string Title, string Route, string Icon, string? Policy = null,
    NavLinkMatch Match = NavLinkMatch.All, string? Role = null);

internal static class SettingsNavigation
{
    // The order defines both the shared menus and the default desktop destination.
    private static readonly SettingsDestination[] Destinations =
    [
        new("مدیریت سامانه", "کاربران", ClientRoutes.Users.Index, "users", AppPolicies.Users.View),
        new("مدیریت سامانه", "تاریخچه تغییرات", ClientRoutes.AuditTrail.Index, "history", AppPolicies.AuditTrail.View),
        new("مدیریت سامانه", "لاگ‌های سامانه", ClientRoutes.Logs.Index, "activity", Role: BuiltinRoles.Administrators),
        new("مدیریت سامانه", "نقش‌ها و دسترسی‌ها", ClientRoutes.Users.RoleClaims, "key", AppPolicies.Users.View)
    ];

    public static async Task<IReadOnlyList<SettingsDestination>> GetVisibleAsync(
        ClaimsPrincipal user, IAuthorizationService authorization)
    {
        if (user.Identity?.IsAuthenticated != true) return [];

        var visible = new List<SettingsDestination>();
        var policyResults = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var item in Destinations)
        {
            if (item.Role is { } role && !user.IsInRole(role)) continue;
            if (item.Policy is not { } policy)
            {
                visible.Add(item);
                continue;
            }

            if (!policyResults.TryGetValue(policy, out var allowed))
            {
                allowed = (await authorization.AuthorizeAsync(user, policy)).Succeeded;
                policyResults.Add(policy, allowed);
            }
            if (allowed) visible.Add(item);
        }
        return visible;
    }
}
