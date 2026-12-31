using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Identity;
using Mkx.Templates.Application.Abstractions;
using Mkx.Templates.Sdk.Server.Domain.Identity;
using Mkx.Templates.Infrastructure;
using Mkx.Templates.Infrastructure.Auditing;
using Mkx.Templates.Infrastructure.Extensions;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.Authorization;
using Mkx.Templates.Shared.DTOs.Logging;
#if (IncludeSample)
using Mkx.Templates.Shared.DTOs.SampleItems;
#endif
using Mkx.Templates.Shared.DTOs.UserAccounts;
using Mkx.Templates.Shared.DTOs.Users;
using Mkx.Templates.Shared.Routes;
using Mkx.Templates.Sdk.Server.Shared.Data;

namespace Mkx.Templates.Tests;

public sealed class TestHost : WebApplicationFactory<Program>
{
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly IAuditChangeNotifier? auditNotifier;
    private readonly IInterceptor? dbInterceptor;
    private readonly QuerySplittingBehavior? querySplittingBehavior;
    internal RecordingSmsSender Sms { get; } = new();
    public TestHost(IAuditChangeNotifier? auditNotifier = null, IInterceptor? dbInterceptor = null, QuerySplittingBehavior? querySplittingBehavior = null)
    {
        this.auditNotifier = auditNotifier;
        this.dbInterceptor = dbInterceptor;
        this.querySplittingBehavior = querySplittingBehavior;
        connection.Open();
    }
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Mkx.Templates", "Server=localhost;Database=unused;Integrated Security=true;TrustServerCertificate=true");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Mkx.Templates"] = "Server=localhost;Database=unused;Integrated Security=true;TrustServerCertificate=true",
            ["Database:ApplyMigrationsOnStartup"] = "false",
            ["Database:SeedOnStartup"] = "false",
            ["Logging:UseSqlStore"] = "false",
            ["BootstrapAdmin:Enabled"] = "false"
        }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<AppDbContext>(); services.RemoveAll<DbContextOptions<AppDbContext>>(); services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options =>
            {
                options.UseSqlite(connection, sqlite =>
                {
                    if (querySplittingBehavior is { } behavior)
                        sqlite.UseQuerySplittingBehavior(behavior);
                });
                if (dbInterceptor is not null)
                    options.AddInterceptors(dbInterceptor);
            });
            if (auditNotifier is not null) services.AddSingleton(auditNotifier);
            services.RemoveAll<IDataProtectionProvider>();
            services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
            services.RemoveAll<ISmsSender>();
            services.AddSingleton<ISmsSender>(Sms);
            services.AddAuthentication(options => { options.DefaultAuthenticateScheme = "Test"; options.DefaultChallengeScheme = "Test"; options.DefaultForbidScheme = "Test"; }).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });

        });
    }
    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = builder.Build();
        using (var scope = host.Services.CreateScope()) scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        host.Start();
        return host;
    }
    public HttpClient Client(params string[] policies)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        if (policies.Length > 0) client.DefaultRequestHeaders.Add("X-Test-Policies", string.Join(',', policies));
        return client;
    }
    protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) connection.Dispose(); }
}
internal sealed class RecordingDbCommandInterceptor : DbCommandInterceptor
{
    private readonly List<string> commands = [];
    public IReadOnlyList<string> Commands => commands;
    public void Clear() => commands.Clear();

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        commands.Add(command.CommandText);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        commands.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        commands.Add(command.CommandText);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        commands.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }
}
internal sealed class RecordingSmsSender : ISmsSender
{
    public bool Accepted { get; set; } = true;
    public List<string> Recipients { get; } = [];
    public Task<bool> SendAsync(string phoneNumber, string message, CancellationToken cancellationToken = default)
    {
        Recipients.Add(phoneNumber);
        return Task.FromResult(Accepted);
    }
}
public sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Test-Policies", out var header)) return Task.FromResult(AuthenticateResult.NoResult());
        var claims = header.ToString().Split(',').Select(policy => policy.StartsWith("Role:", StringComparison.Ordinal)
            ? new Claim(ClaimTypes.Role, policy[5..]) : new Claim(policy, "")).ToList();
        claims.Add(new(ClaimTypes.NameIdentifier, "0195d5ee-0961-7000-9000-000000000001")); claims.Add(new(ClaimTypes.Name, "test-user")); claims.Add(new(ClaimTypes.GivenName, "Test Person"));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")), Scheme.Name)));
    }
}
public class ApiTests
{
    [Fact]
    public void SqlServerMigrationsMatchTheModelWithoutConnectingToADatabase()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Mkx.Templates"] = "Server=localhost;Database=unused;Integrated Security=true;TrustServerCertificate=true"
        }).Build();
        using var services = new ServiceCollection().AddLogging().AddInfrastructure(configuration).BuildServiceProvider();
        using var scope = services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(database.Database.HasPendingModelChanges());
        var sql = database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().GenerateScript();
        Assert.Contains("CREATE TABLE [Passkeys]", sql);
        Assert.Contains("CONSTRAINT [FK_Passkeys_Users_UserId] FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id])", sql);
#if (IncludeSample)
        Assert.Contains("CREATE TABLE [Tests]", sql);
#else
        Assert.DoesNotContain("CREATE TABLE [Tests]", sql);
#endif
    }

    [Fact]
    public async Task RecoveryFormPreservesNativeOtpMappingCooldownAndVerification()
    {
        using var host = new TestHost();
        using var client = host.Client();
        await CreatePhoneUserAsync(host);
        var html = await client.GetStringAsync(ClientRoutes.Accounts.ForgotPassword, Token);
        async Task<string> SubmitAsync(int step, string action, string code = "")
        {
            var csrf = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
            Assert.NotEmpty(csrf);
            using var response = await client.PostAsync(ClientRoutes.Accounts.ForgotPassword, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "forgotPassword",
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(csrf),
                ["Input.Step"] = step.ToString(),
                ["Input.Action"] = action,
                ["Input.PhoneNumber"] = "09123456789",
                ["Input.OtpCode"] = code
            }), Token);
            html = await response.Content.ReadAsStringAsync(Token);
            Assert.True(response.IsSuccessStatusCode, html);
            return WebUtility.HtmlDecode(html);
        }
        var otpPage = await SubmitAsync(1, "request");
        Assert.Contains("name=\"Input.Step\" value=\"2\"", otpPage);
        Assert.Contains("name=\"Input.OtpCode\"", otpPage);
        Assert.Contains("autocomplete=\"one-time-code\"", otpPage);
        Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(otpPage, "class=\"sms-otp-digit").Count);
        Assert.Single(host.Sms.Recipients);
        await SubmitAsync(2, "resend");
        Assert.Single(host.Sms.Recipients);
        string code;
        using (var scope = host.Services.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = await manager.FindByNameAsync("phone-owner");
            code = await manager.GenerateTwoFactorTokenAsync(user!, "Phone");
        }
        // The UI supports Persian digits; the server must accept them too.
        var persianCode = string.Concat(code.Select(digit => (char)('\u06f0' + digit - '0')));
        var passwordPage = await SubmitAsync(2, "verify", persianCode);
        Assert.Contains("name=\"Input.Step\" value=\"3\"", passwordPage);
        Assert.Contains("name=\"Input.NewPassword\"", passwordPage);
        Assert.Contains($"name=\"Input.OtpCode\" value=\"{code}\"", passwordPage);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    internal static async Task CsrfAsync(HttpClient client)
    {
        using var response = await client.GetAsync(ApiUrls.Accounts.Antiforgery(), Token);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Token));
        AssertAntiforgeryCacheHeaders(response);
        var token = await response.Content.ReadFromJsonAsync<AntiforgeryResponse>(Token);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token!.RequestToken);
    }

    private static void AssertAntiforgeryCacheHeaders(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl is { NoCache: true, NoStore: true });
        Assert.Contains(response.Headers.Pragma, directive => directive.Name == "no-cache");
    }
    private static async Task CreatePhoneUserAsync(TestHost host)
    {
        using var scope = host.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser("owner", "phone-owner", phoneNumber: "09123456789")
        {
            Id = Guid.Parse("0195d5ee-0961-7000-9000-000000000001"),
            PhoneNumberConfirmed = true
        };
        Assert.True((await manager.CreateAsync(user)).Succeeded);
        Assert.True((await manager.CreateAsync(new AppUser("other", "other-owner", phoneNumber: "09987654321") { PhoneNumberConfirmed = true })).Succeeded);
    }
    [Fact]
    public async Task PhoneVerificationUsesCurrentUserAndValidatesBeforeSending()
    {
        using var host = new TestHost(); using var client = host.Client("Authenticated"); await CsrfAsync(client); await CreatePhoneUserAsync(host);
        using var foreign = await client.PostAsJsonAsync(ApiUrls.UserAccounts.SendVerificationToken(), new SendVerificationCodeRequest("09987654321", "09111111111"), Token);
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode); Assert.Empty(host.Sms.Recipients);
        using var invalid = await client.PostAsJsonAsync(ApiUrls.UserAccounts.SendVerificationToken(), new SendVerificationCodeRequest("09123456789", "invalid"), Token);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode); Assert.Empty(host.Sms.Recipients);
        using var sent = await client.PostAsJsonAsync(ApiUrls.UserAccounts.SendVerificationToken(), new SendVerificationCodeRequest("09123456789", "09111111111"), Token);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode); Assert.Equal("09123456789", Assert.Single(host.Sms.Recipients));
        using var cooldown = await client.PostAsJsonAsync(ApiUrls.UserAccounts.SendVerificationToken(), new SendVerificationCodeRequest("09123456789", "09122222222"), Token);
        Assert.Equal(HttpStatusCode.BadRequest, cooldown.StatusCode); Assert.Single(host.Sms.Recipients);
    }
    [Fact]
    public async Task SmsFailureDoesNotStartSuccessfulSendCooldown()
    {
        using var host = new TestHost(); using var client = host.Client("Authenticated"); await CsrfAsync(client); await CreatePhoneUserAsync(host);
        host.Sms.Accepted = false;
        using var failed = await client.PostAsJsonAsync(ApiUrls.UserAccounts.SendVerificationToken(), new SendVerificationCodeRequest("09123456789", "09111111111"), Token);
        Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        host.Sms.Accepted = true;
        using var retry = await client.PostAsJsonAsync(ApiUrls.UserAccounts.SendVerificationToken(), new SendVerificationCodeRequest("09123456789", "09111111111"), Token);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
    }
    [Fact]
    public async Task DynamicHtmlDoesNotReceivePublicStaticCacheHeaders()
    {
        using var host = new TestHost(); using var client = host.Client();
        using var page = await client.GetAsync("/", Token);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.False(page.Headers.CacheControl?.Public == true);
    }
    [Theory]
    [InlineData("/Account/Login")]
    [InlineData("/Account/ForgotPassword")]
    public async Task AccountPagesRenderUsingServerAuthenticationProvider(string path)
    {
        using var host = new TestHost(); using var client = host.Client();
        using var response = await client.GetAsync(path, Token);
        var html = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode} {response.Headers.Location}\n{html}");
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<form", html);
        Assert.Contains("__RequestVerificationToken", html);
        AssertAntiforgeryCacheHeaders(response);
        if (path.EndsWith("/Login", StringComparison.Ordinal))
        {
            Assert.Contains("name=\"Input.Username\"", html);
            Assert.Contains("name=\"Input.Password\"", html);
            Assert.Contains("name=\"Input.RememberMe\"", html);
            Assert.Contains("autocomplete=\"username\"", html);
        }
        else Assert.Contains("name=\"Input.PhoneNumber\"", html);
    }
    [Fact]
    public async Task AdministratorCanOpenNativeLogPageAndOldBookmarkRedirects()
    {
        using var host = new TestHost();
        using var client = host.Client($"Role:{Mkx.Templates.Sdk.Server.Shared.Authorization.BuiltinRoles.Administrators}");
        using var entry = await client.GetAsync("/serilog-ui", Token);
        Assert.Equal(HttpStatusCode.Redirect, entry.StatusCode);
        Assert.Equal(ClientRoutes.Logs.Index, entry.Headers.Location!.OriginalString);
        using var response = await client.GetAsync(ClientRoutes.Logs.Index, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("text/html", response.Content.Headers.ContentType!.MediaType!);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task LogApiRejectsAnonymousAndNonAdministrator(bool authenticated, HttpStatusCode status)
    {
        using var host = new TestHost();
        using var client = authenticated ? host.Client("Unrelated") : host.Client();
        using var list = await client.GetAsync(ApiRoutes.Logs.Base, Token);
        using var detail = await client.GetAsync(ApiUrls.Logs.Get(1), Token);
        using var negotiate = await client.PostAsync(ApiRoutes.Logs.Live + "/negotiate?negotiateVersion=1", null, Token);
        Assert.Equal(status, list.StatusCode);
        Assert.Equal(status, detail.StatusCode);
        Assert.Equal(status, negotiate.StatusCode);
    }

    [Fact]
    public async Task LogFeedAcceptsAdministratorNegotiation()
    {
        using var host = new TestHost();
        using var client = host.Client($"Role:{Mkx.Templates.Sdk.Server.Shared.Authorization.BuiltinRoles.Administrators}");
        using var response = await client.PostAsync(ApiRoutes.Logs.Live + "/negotiate?negotiateVersion=1", null, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("connectionToken", await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task LogApiReportsDisabledSqlStorageAndValidatesFilters()
    {
        using var host = new TestHost();
        using var client = host.Client($"Role:{Mkx.Templates.Sdk.Server.Shared.Authorization.BuiltinRoles.Administrators}");
        using var response = await client.GetAsync(ApiRoutes.Logs.Base, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var page = await response.Content.ReadFromJsonAsync<SystemLogPage>(Token);
        Assert.NotNull(page);
        Assert.False(page.Enabled);
        Assert.Empty(page.Entries);
        Assert.Empty(page.Levels);

        using var missing = await client.GetAsync(ApiUrls.Logs.Get(1), Token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var invalid = await client.GetAsync(ApiUrls.Logs.List(new(Take: 101, Level: "Unknown")), Token);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }
#if (IncludeSample)
    [Fact] public async Task AnonymousApiReturns401WithoutHtmlRedirect() { using var host = new TestHost(); using var client = host.Client(); using var response = await client.GetAsync(ApiUrls.SampleItems.List(new()), Token); Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode); Assert.Null(response.Headers.Location); }
    [Fact] public async Task AuthenticatedUserWithoutPolicyGets403() { using var host = new TestHost(); using var client = host.Client("Unrelated"); using var response = await client.GetAsync(ApiUrls.SampleItems.List(new()), Token); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); }
    [Fact] public async Task ReadPolicyDoesNotGrantWrite() { using var host = new TestHost(); using var client = host.Client(AppPolicies.SampleItems.View); await CsrfAsync(client); using var response = await client.PostAsJsonAsync(ApiUrls.SampleItems.Create(), new CreateSampleItemRequest("name", null), Token); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); }
    [Fact] public async Task MutationRequiresAntiforgeryToken() { using var host = new TestHost(); using var client = host.Client(AppPolicies.SampleItems.View, AppPolicies.SampleItems.Manage); using var response = await client.PostAsJsonAsync(ApiUrls.SampleItems.Create(), new CreateSampleItemRequest("name", null), Token); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
    [Fact]
    public async Task CrudPagingAndConcurrencyAreRealDatabaseOperations()
    {
        using var host = new TestHost(); using var client = host.Client(AppPolicies.SampleItems.View, AppPolicies.SampleItems.Manage); await CsrfAsync(client);
        using var created = await client.PostAsJsonAsync(ApiUrls.SampleItems.Create(), new CreateSampleItemRequest("alpha", "description"), Token); Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<GetSampleItemResponse>(Token))!;
        var page = (await client.GetFromJsonAsync<PagedList<GetSampleItemResponse>>(ApiUrls.SampleItems.List(new(Take: 1, Search: "alpha")), Token))!; Assert.Equal(1, page.Total); Assert.Single(page.Data);
        using var updated = await client.PutAsJsonAsync(ApiUrls.SampleItems.Get(item.Id), new UpdateSampleItemRequest("beta", null, item.Version), Token); Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var next = (await updated.Content.ReadFromJsonAsync<GetSampleItemResponse>(Token))!; Assert.NotEqual(item.Version, next.Version);
        using var stale = await client.PutAsJsonAsync(ApiUrls.SampleItems.Get(item.Id), new UpdateSampleItemRequest("stale", null, item.Version), Token); Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode); Assert.Equal("application/problem+json", stale.Content.Headers.ContentType!.MediaType);
        using var deleted = await client.DeleteAsync(ApiUrls.SampleItems.Delete(item.Id, next.Version), Token); Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var missing = await client.GetAsync(ApiUrls.SampleItems.Get(item.Id), Token); Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
    [Fact]
    public async Task ValidationReturnsFieldErrorsAndTraceId()
    {
        using var host = new TestHost(); using var client = host.Client(AppPolicies.SampleItems.View, AppPolicies.SampleItems.Manage); await CsrfAsync(client);
        using var response = await client.PostAsJsonAsync(ApiUrls.SampleItems.Create(), new CreateSampleItemRequest("", null), Token); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(Token); Assert.Contains("errors", json); Assert.Contains("Name", json); Assert.Contains("traceId", json);
    }
#endif
    [Fact] public async Task HealthAndAuthStateAreNoStore() { using var host = new TestHost(); using var client = host.Client(); using var health = await client.GetAsync("/health/live", Token); Assert.Equal(HttpStatusCode.OK, health.StatusCode); using var auth = await client.GetAsync(ApiUrls.Accounts.AuthState(), Token); Assert.True(auth.Headers.CacheControl!.NoStore); }
    [Fact]
    public async Task IdentityPasswordFailureRollsBackAnEarlierProfileUpdate()
    {
        using var host = new TestHost(); using var client = host.Client(AppPolicies.Users.View, AppPolicies.Users.Manage); await CsrfAsync(client);
        using var created = await client.PostAsJsonAsync(ApiUrls.UserManagement.CreateUser(), new CreateUserDto { Name = "original", UserName = "rollback-test", Password = "safe-long-password", Roles = ["Users"] }, Token);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var page = await client.GetFromJsonAsync<PagedList<UserDto>>(ApiUrls.UserManagement.GetUsers(new(Search: "rollback-test")), Token);
        var user = Assert.Single(page!.Data);
        using var failed = await client.PutAsJsonAsync(ApiUrls.UserManagement.UpdateUser(), new UpdateUserDto { Id = user.Id, Name = "should-roll-back", UserName = "rollback-renamed", NewPassword = "aaaaaaaaaaaa", Roles = ["Users"] }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        var after = await client.GetFromJsonAsync<UserDto>(ApiUrls.UserManagement.GetUserById(user.Id), Token);
        Assert.Equal("original", after!.Name);
        Assert.Equal("rollback-test", after.UserName);
    }
    [Fact]
    public async Task UserFiltersApplyBeforePaginationAndPreserveAuthorization()
    {
        using var host = new TestHost();
        using var client = host.Client(AppPolicies.Users.View);
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>();
        foreach (var name in new[] { "Users", "Administrators" })
            if (!await roles.RoleExistsAsync(name)) Assert.True((await roles.CreateAsync(new AppRole(name))).Succeeded);

        var a = new AppUser("Browse A", "browse-a");
        var b = new AppUser("Browse B", "browse-b");
        var c = new AppUser("Browse C", "browse-c");
        var d = new AppUser("Browse D", "browse-d");
        foreach (var user in new[] { a, b, c, d })
            Assert.True((await users.CreateAsync(user)).Succeeded);
        Assert.True((await users.AddToRoleAsync(a, "Users")).Succeeded);
        Assert.True((await users.AddToRoleAsync(b, "Users")).Succeeded);
        Assert.True((await users.AddToRoleAsync(c, "Administrators")).Succeeded);
        Assert.True((await users.AddClaimAsync(a, new Claim(AppPolicies.Users.View, ""))).Succeeded);
        Assert.True((await users.AddClaimAsync(c, new Claim(AppPolicies.Users.View, ""))).Succeeded);
        async Task<PagedList<UserDto>> Read(RequestFilter filter, UserBrowse? browse = null) =>
            (await client.GetFromJsonAsync<PagedList<UserDto>>(ApiUrls.UserManagement.GetUsers(filter, browse), Token))!;

        var all = await Read(new(Search: "browse-"));
        Assert.Equal(4, all.Total);
        var page = await Read(new(Take: 1, Search: "browse-"), new(Role: "Users"));
        Assert.Equal(2, page.Total);
        Assert.Equal(a.Id, Assert.Single(page.Data).Id);
        var second = await Read(new(Skip: 1, Take: 1, Search: "browse-"), new(Role: "Users"));
        Assert.Equal(b.Id, Assert.Single(second.Data).Id);
        var combined = await Read(new(Search: "browse-"), new("Users", true));
        Assert.Equal(a.Id, Assert.Single(combined.Data).Id);
        Assert.Equal(1, combined.Total);
        var withoutClaims = await Read(new(Search: "browse-"), new("Users", false));
        Assert.Equal(b.Id, Assert.Single(withoutClaims.Data).Id);
        var noRole = await Read(new(Search: "browse-"), new("none"));
        Assert.Equal(d.Id, Assert.Single(noRole.Data).Id);
        using var denied = host.Client("Authenticated");
        using var forbidden = await denied.GetAsync(ApiUrls.UserManagement.GetUsers(new(), new("Users")), Token);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task UserManagementCanRenameUserAndUpdateProfile()
    {
        using var host = new TestHost();
        using var client = host.Client(AppPolicies.Users.View, AppPolicies.Users.Manage);
        await CsrfAsync(client);

        using var created = await client.PostAsJsonAsync(ApiUrls.UserManagement.CreateUser(),
            new CreateUserDto { Name = "Before", UserName = "before-rename", Password = "safe-long-password", Roles = ["Users"] }, Token);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);

        var page = await client.GetFromJsonAsync<PagedList<UserDto>>(
            ApiUrls.UserManagement.GetUsers(new(Search: "before-rename")), Token);
        var user = Assert.Single(page!.Data);
        using var updated = await client.PutAsJsonAsync(ApiUrls.UserManagement.UpdateUser(),
            new UpdateUserDto
            {
                Id = user.Id,
                Name = "After",
                UserName = "after-rename",
                Email = "after@example.com",
                PhoneNumber = "09123456789",
                Roles = ["Users"]
            }, Token);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        var after = await client.GetFromJsonAsync<UserDto>(ApiUrls.UserManagement.GetUserById(user.Id), Token);
        Assert.NotNull(after);
        Assert.Equal("After", after.Name);
        Assert.Equal("after-rename", after.UserName);
        Assert.Equal("after@example.com", after.Email);
        Assert.Equal("09123456789", after.PhoneNumber);
        Assert.Contains("Users", after.Roles);
        var renamedPage = await client.GetFromJsonAsync<PagedList<UserDto>>(
            ApiUrls.UserManagement.GetUsers(new(Search: "after-rename")), Token);
        Assert.Equal(user.Id, Assert.Single(renamedPage!.Data).Id);

        // Saving an unchanged username must remain valid.
        using var unchanged = await client.PutAsJsonAsync(ApiUrls.UserManagement.UpdateUser(),
            new UpdateUserDto { Id = user.Id, Name = "After", UserName = "after-rename", Email = after.Email, PhoneNumber = after.PhoneNumber, Roles = ["Users"] }, Token);
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
    }

    [Fact]
    public async Task UserManagementRejectsDuplicateAndBlankUsernameWithoutChangingProfile()
    {
        using var host = new TestHost();
        using var client = host.Client(AppPolicies.Users.View, AppPolicies.Users.Manage);
        await CsrfAsync(client);

        foreach (var userName in new[] { "rename-source", "rename-target" })
        {
            using var created = await client.PostAsJsonAsync(ApiUrls.UserManagement.CreateUser(),
                new CreateUserDto { Name = userName, UserName = userName, Password = "safe-long-password", Roles = ["Users"] }, Token);
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        }
        var page = await client.GetFromJsonAsync<PagedList<UserDto>>(
            ApiUrls.UserManagement.GetUsers(new(Search: "rename-source")), Token);
        var user = Assert.Single(page!.Data);

        using var duplicate = await client.PutAsJsonAsync(ApiUrls.UserManagement.UpdateUser(),
            new UpdateUserDto { Id = user.Id, Name = "changed", UserName = "RENAME-TARGET", Roles = ["Users"] }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

        using var blank = await client.PutAsJsonAsync(ApiUrls.UserManagement.UpdateUser(),
            new UpdateUserDto { Id = user.Id, Name = "changed", UserName = " ", Roles = ["Users"] }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);

        var unchanged = await client.GetFromJsonAsync<UserDto>(ApiUrls.UserManagement.GetUserById(user.Id), Token);
        Assert.NotNull(unchanged);
        Assert.Equal("rename-source", unchanged.UserName);
        Assert.Equal("rename-source", unchanged.Name);
    }

    [Fact]
    public async Task UnknownRoleIsRejectedWithoutCreatingAUser()
    {
        using var host = new TestHost(); using var client = host.Client(AppPolicies.Users.View, AppPolicies.Users.Manage); await CsrfAsync(client);
        using var invalid = await client.PostAsJsonAsync(ApiUrls.UserManagement.CreateUser(), new CreateUserDto { Name = "name", UserName = "invalid-role", Password = "safe-long-password", Roles = ["not-a-builtin-role"] }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var page = await client.GetFromJsonAsync<PagedList<UserDto>>(ApiUrls.UserManagement.GetUsers(new(Search: "invalid-role")), Token); Assert.Equal(0, page!.Total);
    }

    [Fact]
    public async Task UserManagementReadEndpointsProjectExactFieldsRolesAndDirectClaimsCount()
    {
        using var host = new TestHost();
        using var client = host.Client(AppPolicies.Users.View);
        Guid richId, minimalId;
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>();
            foreach (var name in new[] { "Users", "Administrators" })
                if (!await roles.RoleExistsAsync(name)) Assert.True((await roles.CreateAsync(new AppRole(name))).Succeeded);

            var rich = new AppUser("Rich User", "proj-rich", "rich@example.com", "09120001111");
            var minimal = new AppUser("Minimal User", "proj-minimal");
            Assert.True((await users.CreateAsync(rich)).Succeeded);
            Assert.True((await users.CreateAsync(minimal)).Succeeded);
            Assert.True((await users.AddToRolesAsync(rich, ["Users", "Administrators"])).Succeeded);
            Assert.True((await users.AddClaimAsync(rich, new Claim(AppPolicies.Users.View, ""))).Succeeded);
            Assert.True((await users.AddClaimAsync(rich, new Claim(AppPolicies.Users.Manage, ""))).Succeeded);
            richId = rich.Id;
            minimalId = minimal.Id;
        }

        var page = await client.GetFromJsonAsync<PagedList<UserDto>>(ApiUrls.UserManagement.GetUsers(new(Search: "proj-")), Token);
        Assert.NotNull(page);
        Assert.Equal(2, page.Total);
        Assert.Equal(2, page.Data.Count);

        var minimalFromList = Assert.Single(page.Data, u => u.Id == minimalId);
        Assert.Equal("Minimal User", minimalFromList.Name);
        Assert.Equal("proj-minimal", minimalFromList.UserName);
        Assert.Null(minimalFromList.Email);
        Assert.Null(minimalFromList.PhoneNumber);
        Assert.Empty(minimalFromList.Roles);
        Assert.Equal(0, minimalFromList.DirectClaimsCount);

        var richFromList = Assert.Single(page.Data, u => u.Id == richId);
        Assert.Equal("Rich User", richFromList.Name);
        Assert.Equal("proj-rich", richFromList.UserName);
        Assert.Equal("rich@example.com", richFromList.Email);
        Assert.Equal("09120001111", richFromList.PhoneNumber);
        Assert.Equal(["Administrators", "Users"], richFromList.Roles.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(2, richFromList.DirectClaimsCount);

        var richById = await client.GetFromJsonAsync<UserDto>(ApiUrls.UserManagement.GetUserById(richId), Token);
        Assert.NotNull(richById);
        Assert.Equal(richFromList.Id, richById.Id);
        Assert.Equal(richFromList.Name, richById.Name);
        Assert.Equal(richFromList.UserName, richById.UserName);
        Assert.Equal(richFromList.Email, richById.Email);
        Assert.Equal(richFromList.PhoneNumber, richById.PhoneNumber);
        Assert.Equal(["Administrators", "Users"], richById.Roles.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(2, richById.DirectClaimsCount);

        var minimalById = await client.GetFromJsonAsync<UserDto>(ApiUrls.UserManagement.GetUserById(minimalId), Token);
        Assert.NotNull(minimalById);
        Assert.Empty(minimalById.Roles);
        Assert.Equal(0, minimalById.DirectClaimsCount);

        using var missing = await client.GetAsync(ApiUrls.UserManagement.GetUserById(Guid.NewGuid()), Token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task UserManagementReadQueriesProjectOnServerWithoutTrackingOrSelectingClaimRows()
    {
        var recorder = new RecordingDbCommandInterceptor();
        using var host = new TestHost(dbInterceptor: recorder, querySplittingBehavior: QuerySplittingBehavior.SplitQuery);
        Guid targetId;
        using (var seedScope = host.Services.CreateScope())
        {
            var users = seedScope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var roles = seedScope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>();
            if (!await roles.RoleExistsAsync("Users")) Assert.True((await roles.CreateAsync(new AppRole("Users"))).Succeeded);
            var user = new AppUser("Projected User", "sql-proj-user", "sql@example.com", "09123334444");
            Assert.True((await users.CreateAsync(user)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, "Users")).Succeeded);
            Assert.True((await users.AddClaimAsync(user, new Claim(AppPolicies.Users.View, ""))).Succeeded);
            Assert.True((await users.AddClaimAsync(user, new Claim(AppPolicies.Users.Manage, ""))).Succeeded);
            targetId = user.Id;
        }

        using var scope = host.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IUserManagementService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        recorder.Clear();
        var page = await service.GetUsersAsync(new(Search: "sql-proj-"), Token);
        Assert.Single(page.Data);
        Assert.Equal(2, page.Data[0].DirectClaimsCount);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(3, recorder.Commands.Count);
        Assert.All(recorder.Commands, sql =>
        {
            Assert.DoesNotContain("PasswordHash", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SecurityStamp", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ClaimValue", sql, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Contains(recorder.Commands, sql => sql.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase) && sql.Contains("UserClaims", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(recorder.Commands, sql => sql.Contains("UserClaims", StringComparison.OrdinalIgnoreCase) && !sql.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase));

        recorder.Clear();
        var detail = await service.GetUserByIdAsync(targetId, Token);
        Assert.NotNull(detail);
        Assert.Equal(2, detail.DirectClaimsCount);
        Assert.Equal(["Users"], detail.Roles);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(2, recorder.Commands.Count);
        Assert.All(recorder.Commands, sql =>
        {
            Assert.DoesNotContain("PasswordHash", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SecurityStamp", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ClaimValue", sql, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Contains(recorder.Commands, sql => sql.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase) && sql.Contains("UserClaims", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(recorder.Commands, sql => sql.Contains("UserClaims", StringComparison.OrdinalIgnoreCase) && !sql.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase));
    }
}
