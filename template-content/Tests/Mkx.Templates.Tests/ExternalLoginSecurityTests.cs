using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mkx.Templates.Client.Common;
using Mkx.Templates.Infrastructure;
using Mkx.Templates.Sdk.Server.Domain.Identity;
using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Tests;

public sealed class ExternalLoginSecurityTests
{
    private const string LocalPassword = "StrongLocalPass!123";
    private const string ProviderName = "TestOidc";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ExternalCallback_WithPreferredUsernameMatchingExisting2FaUser_DoesNotLinkOrAuthenticate()
    {
        using var host = new ExternalLoginTestHost();
        using var scope = host.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

        var victim = new AppUser("Victim User", "victim_2fa_user")
        {
            Email = "victim@example.test",
            EmailConfirmed = true,
            TwoFactorEnabled = true
        };
        var createResult = await userManager.CreateAsync(victim, LocalPassword);
        Assert.True(createResult.Succeeded, string.Join(", ", createResult.Errors.Select(e => e.Description)));

        using var client = host.CreateBrowserClient();
        var callbackUrl = $"{ClientRoutes.Accounts.ExternalLogin}?Action=LoginCallback&ReturnUrl=/";
        using var req = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        req.Headers.Add("X-Simulate-External-ProviderKey", "attacker-sub-1");
        req.Headers.Add("X-Simulate-External-PreferredUsername", "victim_2fa_user");
        req.Headers.Add("X-Simulate-External-GivenName", "Attacker");
        req.Headers.Add("X-Simulate-External-FamilyName", "User");

        using var resp = await client.SendAsync(req, Token);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        var logins = await userManager.GetLoginsAsync(victim);
        Assert.Empty(logins);

        await AssertUnauthenticatedAsync(client);
    }

    [Fact]
    public async Task ExternalCallback_WithVerifiedEmailOrPhoneCollidingWithExistingAccount_BlocksAutomaticLinking()
    {
        using var host = new ExternalLoginTestHost();
        using var scope = host.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

        var existing = new AppUser("Existing User", "local_user")
        {
            Email = "local@example.test",
            EmailConfirmed = true,
            PhoneNumber = "09120000001",
            PhoneNumberConfirmed = true,
            TwoFactorEnabled = true
        };
        var createResult = await userManager.CreateAsync(existing, LocalPassword);
        Assert.True(createResult.Succeeded, string.Join(", ", createResult.Errors.Select(e => e.Description)));

        var callbackUrl = $"{ClientRoutes.Accounts.ExternalLogin}?Action=LoginCallback&ReturnUrl=/";

        // 1. Colliding verified email
        {
            using var client = host.CreateBrowserClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
            req.Headers.Add("X-Simulate-External-ProviderKey", "attacker-email-key");
            req.Headers.Add("X-Simulate-External-Email", "local@example.test");
            req.Headers.Add("X-Simulate-External-EmailVerified", "true");
            req.Headers.Add("X-Simulate-External-GivenName", "Attacker");
            req.Headers.Add("X-Simulate-External-FamilyName", "Email");

            using var resp = await client.SendAsync(req, Token);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var body = WebUtility.HtmlDecode(await resp.Content.ReadAsStringAsync(Token));
            Assert.Contains("حساب‌های متصل", body);
            Assert.Empty(await userManager.GetLoginsAsync(existing));
            await AssertUnauthenticatedAsync(client);
        }

        // 2. Colliding verified phone number
        {
            using var client = host.CreateBrowserClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
            req.Headers.Add("X-Simulate-External-ProviderKey", "attacker-phone-key");
            req.Headers.Add("X-Simulate-External-PhoneNumber", "09120000001");
            req.Headers.Add("X-Simulate-External-PhoneNumberVerified", "true");
            req.Headers.Add("X-Simulate-External-GivenName", "Attacker");
            req.Headers.Add("X-Simulate-External-FamilyName", "Phone");

            using var resp = await client.SendAsync(req, Token);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var body = WebUtility.HtmlDecode(await resp.Content.ReadAsStringAsync(Token));
            Assert.Contains("حساب‌های متصل", body);
            Assert.Empty(await userManager.GetLoginsAsync(existing));
            await AssertUnauthenticatedAsync(client);
        }

        // 3. Colliding username via verified email matching local UserName
        {
            using var client = host.CreateBrowserClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
            req.Headers.Add("X-Simulate-External-ProviderKey", "attacker-username-key");
            req.Headers.Add("X-Simulate-External-Email", "local_user");
            req.Headers.Add("X-Simulate-External-EmailVerified", "true");
            req.Headers.Add("X-Simulate-External-GivenName", "Attacker");
            req.Headers.Add("X-Simulate-External-FamilyName", "Name");

            using var resp = await client.SendAsync(req, Token);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var body = WebUtility.HtmlDecode(await resp.Content.ReadAsStringAsync(Token));
            Assert.Contains("حساب‌های متصل", body);
            Assert.Empty(await userManager.GetLoginsAsync(existing));
            await AssertUnauthenticatedAsync(client);
        }
    }

    [Fact]
    public async Task ExternalCallback_WithUnverifiedClaims_DoesNotProvisionAccount()
    {
        using var host = new ExternalLoginTestHost();
        using var client = host.CreateBrowserClient();

        var callbackUrl = $"{ClientRoutes.Accounts.ExternalLogin}?Action=LoginCallback&ReturnUrl=/";
        using var req = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        req.Headers.Add("X-Simulate-External-ProviderKey", "unverified-key");
        req.Headers.Add("X-Simulate-External-Email", "unverified@example.test");
        req.Headers.Add("X-Simulate-External-EmailVerified", "false");
        req.Headers.Add("X-Simulate-External-GivenName", "Unverified");
        req.Headers.Add("X-Simulate-External-FamilyName", "User");

        using var resp = await client.SendAsync(req, Token);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        using var scope = host.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        Assert.Null(await userManager.FindByNameAsync("unverified@example.test"));

        await AssertUnauthenticatedAsync(client);
    }

    [Fact]
    public async Task ExternalCallback_LegitimatelyLinkedUserWith2FaEnabled_RedirectsTo2FaChallenge()
    {
        using var host = new ExternalLoginTestHost();
        using var scope = host.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

        var user = new AppUser("Linked 2FA User", "linked_2fa_user")
        {
            Email = "linked2fa@example.test",
            EmailConfirmed = true,
            TwoFactorEnabled = true
        };
        var createResult = await userManager.CreateAsync(user, LocalPassword);
        Assert.True(createResult.Succeeded, string.Join(", ", createResult.Errors.Select(e => e.Description)));

        var linkResult = await userManager.AddLoginAsync(user, new UserLoginInfo(ProviderName, "linked-2fa-key", ProviderName));
        Assert.True(linkResult.Succeeded, string.Join(", ", linkResult.Errors.Select(e => e.Description)));

        using var client = host.CreateBrowserClient();
        var callbackUrl = $"{ClientRoutes.Accounts.ExternalLogin}?Action=LoginCallback&ReturnUrl=/dashboard";
        using var req = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        req.Headers.Add("X-Simulate-External-ProviderKey", "linked-2fa-key");

        using var resp = await client.SendAsync(req, Token);
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);

        var location = resp.Headers.Location?.ToString();
        Assert.NotNull(location);
        Assert.Contains("Account/LoginWith2fa", location, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("returnUrl=%2Fdashboard", location, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rememberMe=False", location, StringComparison.OrdinalIgnoreCase);

        await AssertUnauthenticatedAsync(client);
    }

    [Fact]
    public async Task ExternalCallback_NewUserWithNonCollidingVerifiedEmail_CreatesAccountAndSignsIn()
    {
        using var host = new ExternalLoginTestHost();
        using var client = host.CreateBrowserClient();

        var callbackUrl = $"{ClientRoutes.Accounts.ExternalLogin}?Action=LoginCallback&ReturnUrl=/";
        using var req = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        req.Headers.Add("X-Simulate-External-ProviderKey", "brand-new-key");
        req.Headers.Add("X-Simulate-External-Email", "brandnew@example.test");
        req.Headers.Add("X-Simulate-External-EmailVerified", "true");
        req.Headers.Add("X-Simulate-External-GivenName", "Brand");
        req.Headers.Add("X-Simulate-External-FamilyName", "New");

        using var resp = await client.SendAsync(req, Token);
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        var location = resp.Headers.Location;
        Assert.NotNull(location);
        Assert.Equal("/", location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString);

        using var scope = host.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var created = await userManager.FindByNameAsync("brandnew@example.test");
        Assert.NotNull(created);
        var logins = await userManager.GetLoginsAsync(created);
        Assert.Single(logins);

        using var authStateResp = await client.GetAsync(ApiUrls.Accounts.AuthState(), Token);
        Assert.Equal(HttpStatusCode.OK, authStateResp.StatusCode);
        var userInfo = await authStateResp.Content.ReadFromJsonAsync<UserInfo>(Token);
        Assert.NotNull(userInfo);
        Assert.Contains(userInfo.UserClaims, c => c.Value == "brandnew@example.test");
    }

    private static async Task AssertUnauthenticatedAsync(HttpClient client)
    {
        using var authStateResp = await client.GetAsync(ApiUrls.Accounts.AuthState(), Token);
        Assert.Equal(HttpStatusCode.OK, authStateResp.StatusCode);
        var userInfo = await authStateResp.Content.ReadFromJsonAsync<UserInfo>(Token);
        Assert.NotNull(userInfo);
        Assert.Empty(userInfo.UserClaims);
    }

    private sealed class SimulatedExternalAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : SignOutAuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task HandleSignOutAsync(AuthenticationProperties? properties) => Task.CompletedTask;

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Simulate-External-ProviderKey", out var providerKeyHeader)
                || string.IsNullOrWhiteSpace(providerKeyHeader.ToString()))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var provider = Request.Headers.TryGetValue("X-Simulate-External-Provider", out var providerHeader)
                && !string.IsNullOrWhiteSpace(providerHeader.ToString())
                ? providerHeader.ToString()
                : ProviderName;

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, providerKeyHeader.ToString())
            };

            AddClaimIfPresent(claims, "X-Simulate-External-PreferredUsername", JwtRegisteredClaimNames.PreferredUsername);
            AddClaimIfPresent(claims, "X-Simulate-External-Email", JwtRegisteredClaimNames.Email);
            AddClaimIfPresent(claims, "X-Simulate-External-EmailVerified", JwtRegisteredClaimNames.EmailVerified);
            AddClaimIfPresent(claims, "X-Simulate-External-PhoneNumber", JwtRegisteredClaimNames.PhoneNumber);
            AddClaimIfPresent(claims, "X-Simulate-External-PhoneNumberVerified", JwtRegisteredClaimNames.PhoneNumberVerified);
            AddClaimIfPresent(claims, "X-Simulate-External-GivenName", JwtRegisteredClaimNames.GivenName);
            AddClaimIfPresent(claims, "X-Simulate-External-FamilyName", JwtRegisteredClaimNames.FamilyName);

            var identity = new ClaimsIdentity(claims, IdentityConstants.ExternalScheme);
            var properties = new AuthenticationProperties();
            properties.Items["LoginProvider"] = provider;

            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), properties, IdentityConstants.ExternalScheme);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }

        private void AddClaimIfPresent(List<Claim> claims, string headerName, string claimType)
        {
            if (Request.Headers.TryGetValue(headerName, out var values) && !string.IsNullOrWhiteSpace(values.ToString()))
            {
                claims.Add(new Claim(claimType, values.ToString()));
            }
        }
    }

    private sealed class ExternalLoginTestHost : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection _sqliteConnection;

        public ExternalLoginTestHost()
        {
            _sqliteConnection = new SqliteConnection("Data Source=:memory:");
            _sqliteConnection.Open();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            const string unusedConn = "Server=localhost;Database=unused;Integrated Security=true;TrustServerCertificate=true";

            builder.UseSetting("ConnectionStrings:Mkx.Templates", unusedConn);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Mkx.Templates"] = unusedConn,
                    ["Database:ApplyMigrationsOnStartup"] = "false",
                    ["Database:SeedOnStartup"] = "false",
                    ["Logging:UseSqlStore"] = "false",
                    ["BootstrapAdmin:Enabled"] = "false"
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<AppDbContext>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.AddDbContext<AppDbContext>(options => options.UseSqlite(_sqliteConnection));

                services.RemoveAll<IDataProtectionProvider>();
                services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());

                services.AddTransient<SimulatedExternalAuthHandler>();
                services.PostConfigure<AuthenticationOptions>(options =>
                {
                    var scheme = options.Schemes.FirstOrDefault(s => s.Name == IdentityConstants.ExternalScheme);
                    if (scheme is not null)
                    {
                        scheme.HandlerType = typeof(SimulatedExternalAuthHandler);
                    }
                });
            });
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = builder.Build();
            using (var scope = host.Services.CreateScope())
            {
                scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
            }
            host.Start();
            return host;
        }

        public HttpClient CreateBrowserClient()
        {
            return CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
                HandleCookies = true
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _sqliteConnection.Dispose();
            }
        }
    }
}
