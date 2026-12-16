namespace Mkx.Templates.Shared.Routes;

public static class ClientRoutes
{
    public static class General
    {
        public const string NotFound = "/not-found";
    }

    public static class Dev
    {
        public const string Components = "/dev/components";
        public const string Patterns = Components + "/patterns";
        public const string PatternCities = "/api/dev/operations/cities";
    }

    public static class Home
    {
        public const string Index = "/";
    }

    public static class Accounts
    {
        public const string Prefix = "/Account";
        public const string AccessDenied = $"{Prefix}/AccessDenied";
        public const string ExternalLogin = $"{Prefix}/ExternalLogin";
        public const string Login = $"{Prefix}/Login";
        public const string Lockout = $"{Prefix}/Lockout";
        public const string ForgotPassword = $"{Prefix}/ForgotPassword";
    }

    public static class UserAccounts
    {
        private const string UserAccountsPrefix = "user-accounts";

        public const string Index = $"{UserAccountsPrefix}";
        public const string ChangePassword = $"{UserAccountsPrefix}/change-password";
        public const string Disable2Fa = $"{UserAccountsPrefix}/disable-2fa";
        public const string Email = $"{UserAccountsPrefix}/email";
        public const string ExternalLogins = $"{UserAccountsPrefix}/external-logins";
        public const string Passkeys = $"{UserAccountsPrefix}/passkeys";
        public const string EnableAuthenticator = $"{UserAccountsPrefix}/enable-authenticator";
        public const string GenerateRecoveryCodes = $"{UserAccountsPrefix}/generate-recovery-codes";
        public const string ResetAuthenticator = $"{UserAccountsPrefix}/reset-authenticator";
        public const string SetPassword = $"{UserAccountsPrefix}/set-password";
        public const string TwoFactorAuthentication = $"{UserAccountsPrefix}/two-factor-authentication";
        public const string AccountsList = $"{UserAccountsPrefix}/list";
    }

    public static class Settings
    {
        public const string Index = "/settings";

        public static bool Contains(string path)
        {
            path = path.Split('?', '#')[0].Trim('/');
            return path.Equals(Index.Trim('/'), StringComparison.OrdinalIgnoreCase)
                || path.Equals(Logs.Index.Trim('/') , StringComparison.OrdinalIgnoreCase)
                || path.Equals(AuditTrail.Index.Trim('/') , StringComparison.OrdinalIgnoreCase)
                || path.Equals(Users.Index.Trim('/'), StringComparison.OrdinalIgnoreCase)
                || path.Equals(Users.RoleClaims.Trim('/'), StringComparison.OrdinalIgnoreCase);
        }
    }

    public static class Logs
    {
        public const string Index = "/logs";
    }

    public static class AuditTrail
    {
        public const string Index = "/audit-trail";
    }

    public static class Users
    {
        private const string UsersPrefix = "users";
        public const string Index = UsersPrefix;
        public const string RoleClaims = $"{UsersPrefix}/role-claims";
    }

#if (IncludeSample)
    public static class SampleItems
    {
        public const string Index = "/sample-items";
        public const string Create = Index + "?create=true";
    }
#endif
}
