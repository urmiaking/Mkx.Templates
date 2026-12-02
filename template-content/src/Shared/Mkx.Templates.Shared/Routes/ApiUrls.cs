using Mkx.Templates.Shared.DTOs.Users;
using Mkx.Templates.Sdk.Server.Shared.Data;
using Mkx.Templates.Sdk.Shared.Extensions;

namespace Mkx.Templates.Shared.Routes;

public static class ApiUrls
{
    private static string BuildUrl(params string[] segments) => string.Join("/", segments);

#if (IncludeSample)
    public static class SampleItems
    {
        public static string List(RequestFilter filter) => ApiRoutes.SampleItems.Base.AppendQueryString(filter);
        public static string Create() => ApiRoutes.SampleItems.Base;
        public static string Delete(Guid id, Guid version) => Get(id).AppendQueryString(new { version });
        public static string Get(Guid id) => BuildUrl(ApiRoutes.SampleItems.Base, ApiRoutes.SampleItems.Get)
            .FormatRoute(new { id });
    }
#endif

    public static class Logs
    {
        public static string List(DTOs.Logging.SystemLogFilter filter) => ApiRoutes.Logs.Base.AppendQueryString(filter);
        public static string Get(int id) => BuildUrl(ApiRoutes.Logs.Base, id.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public static class AuditTrail
    {
        public static string List(DTOs.Auditing.AuditFilter filter) => WithFilter(ApiRoutes.AuditTrail.Base, filter);
        public static string Window(DTOs.Auditing.AuditFilter filter) => WithFilter(BuildUrl(ApiRoutes.AuditTrail.Base, ApiRoutes.AuditTrail.Window), filter);
        public static string Get(Guid id) => BuildUrl(ApiRoutes.AuditTrail.Base, id.ToString());

        private static string WithFilter(string url, DTOs.Auditing.AuditFilter filter) => url.AppendQueryString(new
        {
            filter.Skip, filter.Take, filter.Search, filter.Action,
            FromUtc = filter.FromUtc?.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ToUtc = filter.ToUtc?.ToString("O", System.Globalization.CultureInfo.InvariantCulture)
        });
    }

    public static class Accounts
    {
        public static string Antiforgery() => BuildUrl(ApiRoutes.Accounts.Base, ApiRoutes.Accounts.Antiforgery);
        public static string RefreshCaptcha() => BuildUrl(ApiRoutes.Accounts.Base, ApiRoutes.Accounts.RefreshCaptcha);
        public static string PerformExternalLogin() => BuildUrl(ApiRoutes.Accounts.Base, ApiRoutes.Accounts.PerformExternalLogin);
        public static string Logout(string? returnUrl) =>
            BuildUrl(ApiRoutes.Accounts.Base, ApiRoutes.Accounts.Logout).AppendQueryString(new { returnUrl });

        public static string Login(string? returnUrl) =>
            BuildUrl(ApiRoutes.Accounts.Base, ApiRoutes.Accounts.Login).AppendQueryString(new { returnUrl });

        public static string AuthState() =>
            BuildUrl(ApiRoutes.Accounts.Base, ApiRoutes.Accounts.AuthState);
    }

    public static class UserAccounts
    {
        public static string GetCurrentUser() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.GetCurrentUser);

        public static string UpdateFullName() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.UpdateFullName);

        public static string UpdatePhoneNumber() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.UpdatePhoneNumber);

        public static string SendVerificationToken() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.SendVerificationToken);

        public static string UpdateEmail() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.UpdateEmail);

        public static string UpdatePassword() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.UpdatePassword);

        public static string Get2FaStatus() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.Get2FaStatus);

        public static string ForgetDevice() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.ForgetDevice);

        public static string Disable2Fa() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.Disable2Fa);

        public static string GetAuthenticatorKey() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.GetAuthenticatorKey);

        public static string Enable2Fa() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.Enable2Fa);

        public static string GetExternalProviders() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.GetExternalProviders);

        public static string ExternalLogin(string provider) =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.ExternalLogin).AppendQueryString(new { provider });

        public static string GetPasskeys() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.GetPasskeys);

        public static string GetPasskeyCreationOptions() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.GetPasskeyCreationOptions);

        public static string GetPasskeyRequestOptions(string? username) =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.GetPasskeyRequestOptions).AppendQueryString(new { username });

        public static string AddPasskey() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.AddPasskey);

        public static string RemovePasskey(string credentialId) =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.RemovePasskey)
                .FormatRoute(new { credentialId });

        public static string GetAccountsList(RequestFilter filter) =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.GetAccountsList)
                .AppendQueryString(filter);

        public static string LockUser(Guid id) =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.LockUser)
                .FormatRoute(new { id });

        public static string UnlockUser(Guid id) =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.UnlockUser)
                .FormatRoute(new { id });

        public static string CreateAccount() =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.CreateAccount);

        public static string UpdateAccount(Guid id) =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.UpdateAccount)
                .FormatRoute(new { id });

        public static string DeleteAccount(Guid id) =>
            BuildUrl(ApiRoutes.UserAccounts.Base, ApiRoutes.UserAccounts.DeleteAccount)
                .FormatRoute(new { id });
    }

    public static class UserManagement
    {
        public static string GetUsers(RequestFilter filter, UserBrowse? browse = null)
        {
            var url = BuildUrl(ApiRoutes.UserManagement.Base, ApiRoutes.UserManagement.GetUsers).AppendQueryString(filter.Normalize());
            return browse is null ? url : url.AppendQueryString(browse);
        }
        public static string GetUserById(Guid id) => BuildUrl(ApiRoutes.UserManagement.Base, ApiRoutes.UserManagement.GetUserById).FormatRoute(new { id });
        public static string CreateUser() => BuildUrl(ApiRoutes.UserManagement.Base, ApiRoutes.UserManagement.CreateUser);
        public static string UpdateUser() => BuildUrl(ApiRoutes.UserManagement.Base, ApiRoutes.UserManagement.UpdateUser);
        public static string DeleteUser(Guid id) => BuildUrl(ApiRoutes.UserManagement.Base, ApiRoutes.UserManagement.DeleteUser).FormatRoute(new { id });
        public static string GetUserClaimsTree(Guid userId) => BuildUrl(ApiRoutes.UserManagement.Base, ApiRoutes.UserManagement.GetUserClaimsTree).FormatRoute(new { userId });
        public static string UpdateUserClaims(Guid userId) => BuildUrl(ApiRoutes.UserManagement.Base, ApiRoutes.UserManagement.UpdateUserClaims).FormatRoute(new { userId });
        public static string GetRoles() => BuildUrl(ApiRoutes.UserManagement.Base, ApiRoutes.UserManagement.GetRoles);
        public static string GetRoleClaimsTree(string roleName) => BuildUrl(ApiRoutes.UserManagement.Base, ApiRoutes.UserManagement.GetRoleClaimsTree).FormatRoute(new { roleName });
        public static string UpdateRoleClaims(string roleName) => BuildUrl(ApiRoutes.UserManagement.Base, ApiRoutes.UserManagement.UpdateRoleClaims).FormatRoute(new { roleName });
        public static string Enabled() => BuildUrl(ApiRoutes.UserManagement.Base, ApiRoutes.UserManagement.Enabled);
    }
}
