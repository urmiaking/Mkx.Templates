using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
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
using Microsoft.Extensions.Options;
using Mkx.Templates.Client.Common;
using Mkx.Templates.Infrastructure;
using Mkx.Templates.Sdk.Server.Domain.Identity;
using Mkx.Templates.Shared.DTOs.UserAccounts;
using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Tests;

public sealed class PasskeySecurityTests
{
    private const string Password = "Test-password-1234";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LegacyGetRequestOptionsIsBlockedAndNeverIssuesChallenge()
    {
        using var host = new PasskeyTestHost();
        await CreateUserWithPasskeyAsync(host, "enum-target", "Enum Target");
        using var client = host.CreateBrowserClient();

        using var noQuery = await client.GetAsync(ApiUrls.UserAccounts.GetPasskeyRequestOptions(), Token);
        using var withQuery = await client.GetAsync($"{ApiUrls.UserAccounts.GetPasskeyRequestOptions()}?username=enum-target", Token);

        Assert.Contains(noQuery.StatusCode, new[] { HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotFound });
        Assert.Contains(withQuery.StatusCode, new[] { HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotFound });

        var body = await withQuery.Content.ReadAsStringAsync(Token);
        Assert.DoesNotContain("challenge", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("allowCredentials", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("enum-target", body, StringComparison.OrdinalIgnoreCase);
        Assert.False(withQuery.Headers.TryGetValues("Set-Cookie", out _));
    }

    [Fact]
    public async Task PostRequestOptionsRequiresAntiforgeryReturnsNoStoreAndNeverDisclosesAllowCredentials()
    {
        using var host = new PasskeyTestHost();
        var (_, credentialIdBase64Url) = await CreateUserWithPasskeyAsync(host, "existing-passkey-user", "Existing User");
        using var client = host.CreateBrowserClient();

        // Missing antiforgery token must be rejected.
        using var missingToken = await client.PostAsync(ApiUrls.UserAccounts.GetPasskeyRequestOptions(), content: null, Token);
        Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);

        // Fetch valid antiforgery token from SSR /Account/Login page (matching PasskeySubmit.razor).
        var loginHtml = await client.GetStringAsync(ClientRoutes.Accounts.Login, Token);
        var csrfToken = ExtractPasskeyRequestToken(loginHtml);
        Assert.NotEmpty(csrfToken);
        Assert.Contains("request-token-name=\"X-CSRF-TOKEN\"", loginHtml);

        // Invalid antiforgery token must be rejected.
        using var invalidRequest = new HttpRequestMessage(HttpMethod.Post, ApiUrls.UserAccounts.GetPasskeyRequestOptions());
        invalidRequest.Headers.Add("X-CSRF-TOKEN", "invalid-token-value");
        using var invalidResponse = await client.SendAsync(invalidRequest, Token);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);

        // Valid POST even with an attacker-supplied username query string must never disclose allowCredentials or account info.
        using var existingRequest = new HttpRequestMessage(HttpMethod.Post, $"{ApiUrls.UserAccounts.GetPasskeyRequestOptions()}?username=existing-passkey-user");
        existingRequest.Headers.Add("X-CSRF-TOKEN", csrfToken);
        using var existingResponse = await client.SendAsync(existingRequest, Token);
        Assert.Equal(HttpStatusCode.OK, existingResponse.StatusCode);
        AssertNoStoreHeaders(existingResponse);

        var existingOptionsJson = await existingResponse.Content.ReadAsStringAsync(Token);
        AssertDiscoverableRequestOptions(existingOptionsJson, "existing-passkey-user", credentialIdBase64Url);

        // Compare with a nonexistent username — response structure must be indistinguishable (no allowCredentials).
        using var unknownRequest = new HttpRequestMessage(HttpMethod.Post, $"{ApiUrls.UserAccounts.GetPasskeyRequestOptions()}?username=definitely-does-not-exist");
        unknownRequest.Headers.Add("X-CSRF-TOKEN", csrfToken);
        using var unknownResponse = await client.SendAsync(unknownRequest, Token);
        Assert.Equal(HttpStatusCode.OK, unknownResponse.StatusCode);
        AssertNoStoreHeaders(unknownResponse);

        var unknownOptionsJson = await unknownResponse.Content.ReadAsStringAsync(Token);
        AssertDiscoverableRequestOptions(unknownOptionsJson, "existing-passkey-user", credentialIdBase64Url);
    }

    [Fact]
    public async Task RegistrationEnforcesResidentKeyRequiredAndEndToEndDiscoverableLoginAndPasswordFallbackWork()
    {
        using var host = new PasskeyTestHost();
        await CreateUserAsync(host, "e2e-user", "E2E User");

        // Verify IdentityPasskeyOptions registration policy.
        var passkeyOptions = host.Services.GetRequiredService<IOptions<IdentityPasskeyOptions>>().Value;
        Assert.Equal("required", passkeyOptions.ResidentKeyRequirement);
        Assert.Equal("required", passkeyOptions.UserVerificationRequirement);

        using var client = host.CreateBrowserClient();

        // 1. Password fallback sign-in works cleanly and establishes authenticated session.
        var loginPage = await client.GetStringAsync(ClientRoutes.Accounts.Login, Token);
        using var passwordLogin = await SubmitPasswordLoginAsync(client, loginPage, "e2e-user", Password);
        Assert.Equal(HttpStatusCode.Redirect, passwordLogin.StatusCode);

        // 2. Request passkey creation options and verify residentKey: "required".
        using var creationOptionsResponse = await client.GetAsync(ApiUrls.UserAccounts.GetPasskeyCreationOptions(), Token);
        Assert.Equal(HttpStatusCode.OK, creationOptionsResponse.StatusCode);
        AssertNoStoreHeaders(creationOptionsResponse);
        var creationOptionsJson = await creationOptionsResponse.Content.ReadAsStringAsync(Token);
        using (var doc = JsonDocument.Parse(creationOptionsJson))
        {
            var selection = doc.RootElement.GetProperty("authenticatorSelection");
            Assert.Equal("required", selection.GetProperty("residentKey").GetString());
            Assert.Equal("required", selection.GetProperty("userVerification").GetString());
        }

        // 3. Complete cryptographic attestation and register passkey via antiforgery-protected POST.
        var authenticator = VirtualPasskeyAuthenticator.Create(creationOptionsJson, "https://localhost", "localhost");
        var attestationJson = authenticator.CreateAttestationResponse(creationOptionsJson);
        var apiCsrf = await FetchApiAntiforgeryTokenAsync(client);
        using var addPasskeyRequest = new HttpRequestMessage(HttpMethod.Post, ApiUrls.UserAccounts.AddPasskey())
        {
            Content = JsonContent.Create(new CreatePasskeyRequest(attestationJson))
        };
        addPasskeyRequest.Headers.Add("X-CSRF-TOKEN", apiCsrf);
        using var addPasskeyResponse = await client.SendAsync(addPasskeyRequest, Token);
        Assert.Equal(HttpStatusCode.Accepted, addPasskeyResponse.StatusCode);

        // 4. Logout to become anonymous.
        var logoutCsrf = await FetchApiAntiforgeryTokenAsync(client);
        using var logoutRequest = new HttpRequestMessage(HttpMethod.Post, ApiUrls.Accounts.Logout(null));
        logoutRequest.Headers.Add("X-CSRF-TOKEN", logoutCsrf);
        using var logoutResponse = await client.SendAsync(logoutRequest, Token);
        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);

        // 5. End-to-end discoverable passkey sign-in (works for both modal & conditional mediation).
        var anonLoginHtml = await client.GetStringAsync(ClientRoutes.Accounts.Login, Token);
        var passkeyCsrf = ExtractPasskeyRequestToken(anonLoginHtml);
        using var reqOptMsg = new HttpRequestMessage(HttpMethod.Post, ApiUrls.UserAccounts.GetPasskeyRequestOptions());
        reqOptMsg.Headers.Add("X-CSRF-TOKEN", passkeyCsrf);
        using var reqOptResponse = await client.SendAsync(reqOptMsg, Token);
        Assert.Equal(HttpStatusCode.OK, reqOptResponse.StatusCode);
        var reqOptionsJson = await reqOptResponse.Content.ReadAsStringAsync(Token);
        AssertDiscoverableRequestOptions(reqOptionsJson, "e2e-user", authenticator.CredentialIdBase64Url);

        var assertionJson = authenticator.CreateAssertionResponse(reqOptionsJson, signCount: 1);
        using var passkeyLogin = await SubmitPasskeyLoginAsync(client, anonLoginHtml, assertionJson);
        Assert.Equal(HttpStatusCode.Redirect, passkeyLogin.StatusCode);

        // Verify authenticated session via auth-state endpoint.
        using var authState = await client.GetAsync(ApiUrls.Accounts.AuthState(), Token);
        Assert.Equal(HttpStatusCode.OK, authState.StatusCode);
        var authStateJson = await authState.Content.ReadAsStringAsync(Token);
        Assert.Contains("e2e-user", authStateJson);
    }

    [Fact]
    public async Task BlazorWasmClientUserAccountServiceUsesPostWithAntiforgeryHandlerEndToEnd()
    {
        using var host = new PasskeyTestHost();
        var (_, credentialIdBase64Url) = await CreateUserWithPasskeyAsync(host, "wasm-user", "Wasm User");

        var baseAddress = new Uri("https://localhost");
        using var cookies = new CookieContainerHandler(host.Server.CreateHandler());
        using var antiforgeryHandler = new AntiforgeryHandler(baseAddress) { InnerHandler = cookies };
        using var httpClient = new HttpClient(antiforgeryHandler) { BaseAddress = baseAddress };

        var wasmService = new Mkx.Templates.Client.Services.UserAccountService(httpClient, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var optionsJson = await wasmService.GetPasskeyRequestOptionsAsync(Token);

        AssertDiscoverableRequestOptions(optionsJson, "wasm-user", credentialIdBase64Url);
    }

    [Fact]
    public async Task WebAuthnSecurityPropertiesEnforceExpirationSingleUseReplayOriginRpIdAndZeroDisclosure()
    {
        var timeProvider = new MutableTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        using var host = new PasskeyTestHost(timeProvider: timeProvider);
        var (authenticator, credentialIdBase64Url) = await CreateUserWithPasskeyAsync(host, "webauthn-sec-user", "Security User");

        // Helper to run an assertion attempt and verify it fails with generic error and zero disclosure.
        async Task AssertPasskeySignInRejectedWithoutDisclosureAsync(
            HttpClient client,
            string loginHtml,
            string assertionJson)
        {
            using var response = await SubmitPasskeyLoginAsync(client, loginHtml, assertionJson);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Token));
            Assert.Contains("خطا در احراز هویت اثر انگشت. لطفا مجدد تلاش کنید", body);
            Assert.DoesNotContain("webauthn-sec-user", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(credentialIdBase64Url, body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("InvalidOrigin", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("InvalidRelyingPartyIDHash", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SignCount", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("InvalidChallenge", body, StringComparison.OrdinalIgnoreCase);
        }

        // 1. Origin validation: wrong origin must be rejected.
        {
            using var client = host.CreateBrowserClient();
            var (loginHtml, optionsJson) = await BeginPasskeySignInAsync(client);
            var badOriginAssertion = authenticator.CreateAssertionResponse(optionsJson, signCount: 1, originOverride: "https://evil.example");
            await AssertPasskeySignInRejectedWithoutDisclosureAsync(client, loginHtml, badOriginAssertion);
        }

        // 2. RP ID validation: wrong rpIdHash must be rejected.
        {
            using var client = host.CreateBrowserClient();
            var (loginHtml, optionsJson) = await BeginPasskeySignInAsync(client);
            var badRpAssertion = authenticator.CreateAssertionResponse(optionsJson, signCount: 1, rpIdOverride: "evil.example");
            await AssertPasskeySignInRejectedWithoutDisclosureAsync(client, loginHtml, badRpAssertion);
        }

        // 3. Challenge expiration: advancing clock past AuthenticatorTimeout (5 minutes) must reject.
        {
            using var client = host.CreateBrowserClient();
            var (loginHtml, optionsJson) = await BeginPasskeySignInAsync(client);
            var validAssertion = authenticator.CreateAssertionResponse(optionsJson, signCount: 1);
            timeProvider.Advance(TimeSpan.FromMinutes(6));
            await AssertPasskeySignInRejectedWithoutDisclosureAsync(client, loginHtml, validAssertion);
        }

        // 4. Single-use challenge: valid assertion succeeds once, replaying the exact same assertion/challenge fails.
        {
            using var client = host.CreateBrowserClient();
            var (loginHtml, optionsJson) = await BeginPasskeySignInAsync(client);
            var assertion = authenticator.CreateAssertionResponse(optionsJson, signCount: 5);

            using var firstAttempt = await SubmitPasskeyLoginAsync(client, loginHtml, assertion);
            Assert.Equal(HttpStatusCode.Redirect, firstAttempt.StatusCode);

            // Sign out and attempt to reuse the consumed challenge/assertion without requesting a new challenge.
            var logoutCsrf = await FetchApiAntiforgeryTokenAsync(client);
            using var logoutReq = new HttpRequestMessage(HttpMethod.Post, ApiUrls.Accounts.Logout(null));
            logoutReq.Headers.Add("X-CSRF-TOKEN", logoutCsrf);
            using var logoutRes = await client.SendAsync(logoutReq, Token);
            Assert.Equal(HttpStatusCode.NoContent, logoutRes.StatusCode);

            var freshLoginHtml = await client.GetStringAsync(ClientRoutes.Accounts.Login, Token);
            await AssertPasskeySignInRejectedWithoutDisclosureAsync(client, freshLoginHtml, assertion);
        }

        // 5. Replay protection: signCount <= storedSignCount (5) on a fresh challenge must be rejected,
        //    while signCount > storedSignCount (6) succeeds.
        {
            using var client = host.CreateBrowserClient();
            var (loginHtml, optionsJson) = await BeginPasskeySignInAsync(client);
            var replayedCounterAssertion = authenticator.CreateAssertionResponse(optionsJson, signCount: 5);
            await AssertPasskeySignInRejectedWithoutDisclosureAsync(client, loginHtml, replayedCounterAssertion);

            var (loginHtml2, optionsJson2) = await BeginPasskeySignInAsync(client);
            var higherCounterAssertion = authenticator.CreateAssertionResponse(optionsJson2, signCount: 6);
            using var accepted = await SubmitPasskeyLoginAsync(client, loginHtml2, higherCounterAssertion);
            Assert.Equal(HttpStatusCode.Redirect, accepted.StatusCode);
        }

        // 6. Unknown credential ID must fail with the exact same generic error and zero disclosure.
        {
            using var client = host.CreateBrowserClient();
            var (loginHtml, optionsJson) = await BeginPasskeySignInAsync(client);
            var unknownAuthenticator = VirtualPasskeyAuthenticator.CreateForRelyingParty("https://localhost", "localhost");
            var unknownAssertion = unknownAuthenticator.CreateAssertionResponse(optionsJson, signCount: 1);
            await AssertPasskeySignInRejectedWithoutDisclosureAsync(client, loginHtml, unknownAssertion);
        }

        // 7. Login form POST without antiforgery token must be rejected (400 Bad Request).
        {
            using var client = host.CreateBrowserClient();
            using var missingCsrf = await client.PostAsync(ClientRoutes.Accounts.Login, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "login",
                ["Input.Passkey.CredentialJson"] = "{}"
            }), Token);
            Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        }
    }

    [Fact]
    public async Task RateLimitingEnforcesAuthBucketPreventsIpSpoofingHonorsTrustedProxyAndSupportsSharedNat()
    {
        using var host = new PasskeyTestHost(knownProxies: ["10.0.0.5"]);

        // 1. Untrusted client cannot bypass 20/min auth limit by spoofing X-Forwarded-For or X-Real-IP.
        {
            using var client = host.CreateBrowserClient();
            var csrf = await FetchApiAntiforgeryTokenAsync(client, remoteIp: "203.0.113.10");

            for (var i = 1; i <= 20; i++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, ApiUrls.UserAccounts.GetPasskeyRequestOptions());
                req.Headers.Add("X-CSRF-TOKEN", csrf);
                req.Headers.Add("X-Test-Remote-IP", "203.0.113.10");
                req.Headers.Add("X-Forwarded-For", $"198.51.100.{i}");
                req.Headers.Add("X-Real-IP", $"192.0.2.{i}");
                using var res = await client.SendAsync(req, Token);
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            }

            using var blockedReq = new HttpRequestMessage(HttpMethod.Post, ApiUrls.UserAccounts.GetPasskeyRequestOptions());
            blockedReq.Headers.Add("X-CSRF-TOKEN", csrf);
            blockedReq.Headers.Add("X-Test-Remote-IP", "203.0.113.10");
            blockedReq.Headers.Add("X-Forwarded-For", "198.51.100.250");
            blockedReq.Headers.Add("X-Real-IP", "192.0.2.250");
            using var blockedRes = await client.SendAsync(blockedReq, Token);
            Assert.Equal(HttpStatusCode.TooManyRequests, blockedRes.StatusCode);
            Assert.Equal("60", blockedRes.Headers.RetryAfter?.Delta?.TotalSeconds.ToString());
        }

        // 2. Trusted proxy (10.0.0.5) resolves real client IP from rightmost X-Forwarded-For entry
        //    and ignores attacker-spoofed leftmost X-Forwarded-For entries (ForwardLimit = 1).
        {
            using var clientA = host.CreateBrowserClient();
            var csrfA = await FetchApiAntiforgeryTokenAsync(clientA, remoteIp: "10.0.0.5", forwardedFor: "198.51.100.21");

            for (var i = 1; i <= 20; i++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, ApiUrls.UserAccounts.GetPasskeyRequestOptions());
                req.Headers.Add("X-CSRF-TOKEN", csrfA);
                req.Headers.Add("X-Test-Remote-IP", "10.0.0.5");
                // Attacker prepends a different spoofed IP on every request, proxy appends real client IP.
                req.Headers.Add("X-Forwarded-For", $"192.0.2.{i}, 198.51.100.21");
                using var res = await clientA.SendAsync(req, Token);
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            }

            // 21st request from 198.51.100.21 via trusted proxy is blocked even with a new spoofed leftmost IP.
            using var blockedA = new HttpRequestMessage(HttpMethod.Post, ApiUrls.UserAccounts.GetPasskeyRequestOptions());
            blockedA.Headers.Add("X-CSRF-TOKEN", csrfA);
            blockedA.Headers.Add("X-Test-Remote-IP", "10.0.0.5");
            blockedA.Headers.Add("X-Forwarded-For", "192.0.2.254, 198.51.100.21");
            using var blockedResA = await clientA.SendAsync(blockedA, Token);
            Assert.Equal(HttpStatusCode.TooManyRequests, blockedResA.StatusCode);

            // Different real client behind the same trusted proxy is NOT affected.
            using var clientB = host.CreateBrowserClient();
            var csrfB = await FetchApiAntiforgeryTokenAsync(clientB, remoteIp: "10.0.0.5", forwardedFor: "198.51.100.22");
            using var reqB = new HttpRequestMessage(HttpMethod.Post, ApiUrls.UserAccounts.GetPasskeyRequestOptions());
            reqB.Headers.Add("X-CSRF-TOKEN", csrfB);
            reqB.Headers.Add("X-Test-Remote-IP", "10.0.0.5");
            reqB.Headers.Add("X-Forwarded-For", "198.51.100.22");
            using var resB = await clientB.SendAsync(reqB, Token);
            Assert.Equal(HttpStatusCode.OK, resB.StatusCode);
        }

        // 3. Shared NAT behavior: multiple legitimate users behind the same office NAT IP can request
        //    passkey options and sign in concurrently without hitting 429, while safe GETs stay unthrottled.
        {
            const string sharedNatIp = "198.51.100.99";
            for (var userIndex = 1; userIndex <= 6; userIndex++)
            {
                using var natUserClient = host.CreateBrowserClient();
                var loginReq = new HttpRequestMessage(HttpMethod.Get, ClientRoutes.Accounts.Login);
                loginReq.Headers.Add("X-Test-Remote-IP", "10.0.0.5");
                loginReq.Headers.Add("X-Forwarded-For", sharedNatIp);
                using var loginRes = await natUserClient.SendAsync(loginReq, Token);
                Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);

                var html = await loginRes.Content.ReadAsStringAsync(Token);
                var csrf = ExtractPasskeyRequestToken(html);

                // Each user makes 2 passkey request-options calls (12 total <= 20/min budget).
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, ApiUrls.UserAccounts.GetPasskeyRequestOptions());
                    req.Headers.Add("X-CSRF-TOKEN", csrf);
                    req.Headers.Add("X-Test-Remote-IP", "10.0.0.5");
                    req.Headers.Add("X-Forwarded-For", sharedNatIp);
                    using var res = await natUserClient.SendAsync(req, Token);
                    Assert.Equal(HttpStatusCode.OK, res.StatusCode);
                }
            }
        }
    }

    private static void AssertNoStoreHeaders(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl?.NoStore == true, $"Expected Cache-Control: no-store, got: {response.Headers.CacheControl}");
        Assert.Contains(response.Headers.Pragma, d => string.Equals(d.Name, "no-cache", StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertDiscoverableRequestOptions(string optionsJson, string secretUsername, string secretCredentialId)
    {
        Assert.DoesNotContain(secretUsername, optionsJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretCredentialId, optionsJson, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(optionsJson);
        Assert.True(doc.RootElement.TryGetProperty("challenge", out var challenge) && !string.IsNullOrWhiteSpace(challenge.GetString()));
        if (doc.RootElement.TryGetProperty("allowCredentials", out var allowCredentials))
        {
            Assert.True(
                allowCredentials.ValueKind == JsonValueKind.Null ||
                (allowCredentials.ValueKind == JsonValueKind.Array && allowCredentials.GetArrayLength() == 0),
                $"Expected empty or omitted allowCredentials, got: {allowCredentials}");
        }
    }

    private static async Task<string> FetchApiAntiforgeryTokenAsync(
        HttpClient client,
        string? remoteIp = null,
        string? forwardedFor = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, ApiUrls.Accounts.Antiforgery());
        if (remoteIp is not null) req.Headers.Add("X-Test-Remote-IP", remoteIp);
        if (forwardedFor is not null) req.Headers.Add("X-Forwarded-For", forwardedFor);
        using var res = await client.SendAsync(req, Token);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadFromJsonAsync<AntiforgeryResponse>(Token);
        Assert.False(string.IsNullOrWhiteSpace(payload?.RequestToken));
        return payload!.RequestToken;
    }

    private static async Task<(string LoginHtml, string RequestOptionsJson)> BeginPasskeySignInAsync(HttpClient client)
    {
        var loginHtml = await client.GetStringAsync(ClientRoutes.Accounts.Login, Token);
        var csrf = ExtractPasskeyRequestToken(loginHtml);
        using var req = new HttpRequestMessage(HttpMethod.Post, ApiUrls.UserAccounts.GetPasskeyRequestOptions());
        req.Headers.Add("X-CSRF-TOKEN", csrf);
        using var res = await client.SendAsync(req, Token);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        AssertNoStoreHeaders(res);
        var optionsJson = await res.Content.ReadAsStringAsync(Token);
        return (loginHtml, optionsJson);
    }

    private static async Task<HttpResponseMessage> SubmitPasswordLoginAsync(HttpClient client, string loginHtml, string username, string password)
    {
        var csrf = ExtractFormAntiforgeryToken(loginHtml);
        return await client.PostAsync(ClientRoutes.Accounts.Login, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = csrf,
            ["Input.Username"] = username,
            ["Input.Password"] = password
        }), Token);
    }

    private static async Task<HttpResponseMessage> SubmitPasskeyLoginAsync(HttpClient client, string loginHtml, string credentialJson)
    {
        var csrf = ExtractFormAntiforgeryToken(loginHtml);
        return await client.PostAsync(ClientRoutes.Accounts.Login, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = csrf,
            ["Input.Passkey.CredentialJson"] = credentialJson
        }), Token);
    }

    private static string ExtractFormAntiforgeryToken(string html)
    {
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "Missing __RequestVerificationToken in form HTML.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static string ExtractPasskeyRequestToken(string html)
    {
        var match = Regex.Match(html, "request-token-value=\"([^\"]+)\"");
        Assert.True(match.Success, "Missing request-token-value on <passkey-submit>.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static async Task<AppUser> CreateUserAsync(PasskeyTestHost host, string username, string fullName)
    {
        using var scope = host.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser(fullName, username);
        var result = await userManager.CreateAsync(user, Password);
        Assert.True(result.Succeeded, string.Join(", ", result.Errors.Select(e => e.Description)));
        return user;
    }

    private static async Task<(VirtualPasskeyAuthenticator Authenticator, string CredentialIdBase64Url)> CreateUserWithPasskeyAsync(
        PasskeyTestHost host,
        string username,
        string fullName)
    {
        await CreateUserAsync(host, username, fullName);
        using var client = host.CreateBrowserClient();

        var loginHtml = await client.GetStringAsync(ClientRoutes.Accounts.Login, Token);
        using var loginRes = await SubmitPasswordLoginAsync(client, loginHtml, username, Password);
        Assert.Equal(HttpStatusCode.Redirect, loginRes.StatusCode);

        using var creationRes = await client.GetAsync(ApiUrls.UserAccounts.GetPasskeyCreationOptions(), Token);
        Assert.Equal(HttpStatusCode.OK, creationRes.StatusCode);
        var creationOptionsJson = await creationRes.Content.ReadAsStringAsync(Token);

        var authenticator = VirtualPasskeyAuthenticator.Create(creationOptionsJson, "https://localhost", "localhost");
        var attestationJson = authenticator.CreateAttestationResponse(creationOptionsJson);

        var csrf = await FetchApiAntiforgeryTokenAsync(client);
        using var addReq = new HttpRequestMessage(HttpMethod.Post, ApiUrls.UserAccounts.AddPasskey())
        {
            Content = JsonContent.Create(new CreatePasskeyRequest(attestationJson))
        };
        addReq.Headers.Add("X-CSRF-TOKEN", csrf);
        using var addRes = await client.SendAsync(addReq, Token);
        Assert.Equal(HttpStatusCode.Accepted, addRes.StatusCode);

        return (authenticator, authenticator.CredentialIdBase64Url);
    }

    private sealed class PasskeyTestHost : WebApplicationFactory<Program>
    {
        private readonly string? _sqlServerConnectionString;
        private readonly SqliteConnection? _sqliteConnection;
        private readonly string[] _knownProxies;
        private readonly TimeProvider? _timeProvider;

        public PasskeyTestHost(string[]? knownProxies = null, TimeProvider? timeProvider = null)
        {
            _knownProxies = knownProxies ?? [];
            _timeProvider = timeProvider;
            var baseSqlConn = Environment.GetEnvironmentVariable("MKX_TEST_SQLSERVER_CONNECTION");
            if (string.IsNullOrWhiteSpace(baseSqlConn))
            {
                _sqliteConnection = new SqliteConnection("Data Source=:memory:");
                _sqliteConnection.Open();
            }
            else
            {
                var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(baseSqlConn)
                {
                    InitialCatalog = $"MkxPasskeyTest_{Guid.NewGuid():N}"
                };
                _sqlServerConnectionString = builder.ConnectionString;
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            var effectiveConn = string.IsNullOrWhiteSpace(_sqlServerConnectionString)
                ? "Server=localhost;Database=unused;Integrated Security=true;TrustServerCertificate=true"
                : _sqlServerConnectionString;

            builder.UseSetting("ConnectionStrings:Mkx.Templates", effectiveConn);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Mkx.Templates"] = effectiveConn,
                    ["Database:ApplyMigrationsOnStartup"] = "false",
                    ["Database:SeedOnStartup"] = "false",
                    ["Logging:UseSqlStore"] = "false",
                    ["BootstrapAdmin:Enabled"] = "false"
                };
                for (var i = 0; i < _knownProxies.Length; i++)
                {
                    settings[$"ReverseProxy:KnownProxies:{i}"] = _knownProxies[i];
                }
                config.AddInMemoryCollection(settings);
            });

            builder.ConfigureTestServices(services =>
            {
                if (_sqliteConnection is not null)
                {
                    services.RemoveAll<AppDbContext>();
                    services.RemoveAll<DbContextOptions<AppDbContext>>();
                    services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                    services.AddDbContext<AppDbContext>(options => options.UseSqlite(_sqliteConnection));
                }

                services.RemoveAll<IDataProtectionProvider>();
                services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());

                if (_timeProvider is not null)
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton(_timeProvider);
                }

                services.AddSingleton<IStartupFilter>(new TestRemoteIpStartupFilter());
            });
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = builder.Build();
            using (var scope = host.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (_sqliteConnection is not null)
                {
                    db.Database.EnsureCreated();
                }
                else
                {
                    db.Database.Migrate();
                }
            }
            host.Start();
            return host;
        }

        public HttpClient CreateBrowserClient()
        {
            var client = CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
                HandleCookies = true
            });
            client.DefaultRequestHeaders.Add("Origin", "https://localhost");
            return client;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _sqlServerConnectionString is not null)
            {
                try
                {
                    using var scope = Services.CreateScope();
                    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeleted();
                }
                catch
                {
                    // Best-effort cleanup of temporary SQL Server test database.
                }
            }
            base.Dispose(disposing);
            if (disposing)
            {
                _sqliteConnection?.Dispose();
            }
        }
    }

    private sealed class TestRemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, middlewareNext) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Remote-IP", out var ipHeader)
                    && IPAddress.TryParse(ipHeader.ToString(), out var ip))
                {
                    context.Connection.RemoteIpAddress = ip;
                }
                await middlewareNext(context);
            });
            next(app);
        };
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class CookieContainerHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
    {
        private readonly CookieContainer _cookies = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var cookieHeader = _cookies.GetCookieHeader(uri);
            if (!string.IsNullOrEmpty(cookieHeader))
            {
                request.Headers.Remove("Cookie");
                request.Headers.Add("Cookie", cookieHeader);
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                foreach (var setCookie in setCookies)
                {
                    _cookies.SetCookies(uri, setCookie);
                }
            }
            return response;
        }
    }

    private sealed class VirtualPasskeyAuthenticator : IDisposable
    {
        private readonly ECDsa _key;
        private readonly byte[] _credentialId;
        private readonly byte[] _userHandle;
        private readonly string _origin;
        private readonly string _rpId;

        private VirtualPasskeyAuthenticator(ECDsa key, byte[] credentialId, byte[] userHandle, string origin, string rpId)
        {
            _key = key;
            _credentialId = credentialId;
            _userHandle = userHandle;
            _origin = origin;
            _rpId = rpId;
        }

        public string CredentialIdBase64Url => Base64UrlEncode(_credentialId);

        public static VirtualPasskeyAuthenticator Create(string creationOptionsJson, string origin, string rpId)
        {
            using var doc = JsonDocument.Parse(creationOptionsJson);
            var userIdBase64Url = doc.RootElement.GetProperty("user").GetProperty("id").GetString()!;
            var userHandle = Base64UrlDecode(userIdBase64Url);
            var credentialId = RandomNumberGenerator.GetBytes(32);
            return new VirtualPasskeyAuthenticator(ECDsa.Create(ECCurve.NamedCurves.nistP256), credentialId, userHandle, origin, rpId);
        }

        public static VirtualPasskeyAuthenticator CreateForRelyingParty(string origin, string rpId)
            => new(ECDsa.Create(ECCurve.NamedCurves.nistP256), RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(16), origin, rpId);

        public string CreateAttestationResponse(string creationOptionsJson)
        {
            using var doc = JsonDocument.Parse(creationOptionsJson);
            var challenge = doc.RootElement.GetProperty("challenge").GetString()!;

            var clientDataJson = JsonSerializer.Serialize(new
            {
                type = "webauthn.create",
                challenge,
                origin = _origin,
                crossOrigin = false
            });
            var clientDataBytes = Encoding.UTF8.GetBytes(clientDataJson);

            var rpIdHash = SHA256.HashData(Encoding.UTF8.GetBytes(_rpId));
            var parameters = _key.ExportParameters(includePrivateParameters: false);
            var cosePublicKey = EncodeCoseEc2P256PublicKey(parameters.Q.X!, parameters.Q.Y!);

            using var authDataStream = new MemoryStream();
            authDataStream.Write(rpIdHash);
            authDataStream.WriteByte(0x45); // UP (0x01) | UV (0x04) | AT (0x40)
            WriteUInt32BigEndian(authDataStream, 0);
            authDataStream.Write(new byte[16]); // AAGUID
            WriteUInt16BigEndian(authDataStream, (ushort)_credentialId.Length);
            authDataStream.Write(_credentialId);
            authDataStream.Write(cosePublicKey);
            var authData = authDataStream.ToArray();

            var attestationObject = EncodeNoneAttestationObject(authData);

            return JsonSerializer.Serialize(new
            {
                id = CredentialIdBase64Url,
                rawId = CredentialIdBase64Url,
                type = "public-key",
                response = new
                {
                    clientDataJSON = Base64UrlEncode(clientDataBytes),
                    attestationObject = Base64UrlEncode(attestationObject),
                    transports = new[] { "internal" }
                },
                clientExtensionResults = new { }
            });
        }

        public string CreateAssertionResponse(
            string requestOptionsJson,
            uint signCount,
            string? originOverride = null,
            string? rpIdOverride = null)
        {
            using var doc = JsonDocument.Parse(requestOptionsJson);
            var challenge = doc.RootElement.GetProperty("challenge").GetString()!;

            var clientDataJson = JsonSerializer.Serialize(new
            {
                type = "webauthn.get",
                challenge,
                origin = originOverride ?? _origin,
                crossOrigin = false
            });
            var clientDataBytes = Encoding.UTF8.GetBytes(clientDataJson);
            var clientDataHash = SHA256.HashData(clientDataBytes);

            var rpIdHash = SHA256.HashData(Encoding.UTF8.GetBytes(rpIdOverride ?? _rpId));
            using var authDataStream = new MemoryStream();
            authDataStream.Write(rpIdHash);
            authDataStream.WriteByte(0x05); // UP (0x01) | UV (0x04)
            WriteUInt32BigEndian(authDataStream, signCount);
            var authData = authDataStream.ToArray();

            var signedData = new byte[authData.Length + clientDataHash.Length];
            Buffer.BlockCopy(authData, 0, signedData, 0, authData.Length);
            Buffer.BlockCopy(clientDataHash, 0, signedData, authData.Length, clientDataHash.Length);
            var signature = _key.SignData(signedData, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

            return JsonSerializer.Serialize(new
            {
                id = CredentialIdBase64Url,
                rawId = CredentialIdBase64Url,
                type = "public-key",
                response = new
                {
                    clientDataJSON = Base64UrlEncode(clientDataBytes),
                    authenticatorData = Base64UrlEncode(authData),
                    signature = Base64UrlEncode(signature),
                    userHandle = Base64UrlEncode(_userHandle)
                },
                clientExtensionResults = new { }
            });
        }

        public void Dispose() => _key.Dispose();

        private static byte[] EncodeCoseEc2P256PublicKey(byte[] x, byte[] y)
        {
            using var ms = new MemoryStream();
            ms.WriteByte(0xA5); // map(5)
            ms.WriteByte(0x01); ms.WriteByte(0x02); // 1 (kty): 2 (EC2)
            ms.WriteByte(0x03); ms.WriteByte(0x26); // 3 (alg): -7 (ES256)
            ms.WriteByte(0x20); ms.WriteByte(0x01); // -1 (crv): 1 (P-256)
            ms.WriteByte(0x21); WriteCborByteString(ms, x); // -2 (x)
            ms.WriteByte(0x22); WriteCborByteString(ms, y); // -3 (y)
            return ms.ToArray();
        }

        private static byte[] EncodeNoneAttestationObject(byte[] authData)
        {
            using var ms = new MemoryStream();
            ms.WriteByte(0xA3); // map(3)
            WriteCborTextString(ms, "fmt");
            WriteCborTextString(ms, "none");
            WriteCborTextString(ms, "attStmt");
            ms.WriteByte(0xA0); // map(0)
            WriteCborTextString(ms, "authData");
            WriteCborByteString(ms, authData);
            return ms.ToArray();
        }

        private static void WriteCborTextString(Stream stream, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            stream.WriteByte((byte)(0x60 | bytes.Length));
            stream.Write(bytes);
        }

        private static void WriteCborByteString(Stream stream, byte[] bytes)
        {
            if (bytes.Length < 24)
            {
                stream.WriteByte((byte)(0x40 | bytes.Length));
            }
            else if (bytes.Length <= 255)
            {
                stream.WriteByte(0x58);
                stream.WriteByte((byte)bytes.Length);
            }
            else
            {
                stream.WriteByte(0x59);
                WriteUInt16BigEndian(stream, (ushort)bytes.Length);
            }
            stream.Write(bytes);
        }

        private static void WriteUInt16BigEndian(Stream stream, ushort value)
        {
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)(value & 0xFF));
        }

        private static void WriteUInt32BigEndian(Stream stream, uint value)
        {
            stream.WriteByte((byte)(value >> 24));
            stream.WriteByte((byte)((value >> 16) & 0xFF));
            stream.WriteByte((byte)((value >> 8) & 0xFF));
            stream.WriteByte((byte)(value & 0xFF));
        }

        private static string Base64UrlEncode(byte[] bytes)
            => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[] Base64UrlDecode(string value)
        {
            var padded = value.Replace('-', '+').Replace('_', '/');
            var mod = padded.Length % 4;
            if (mod == 2) padded += "==";
            else if (mod == 3) padded += "=";
            return Convert.FromBase64String(padded);
        }
    }
}
