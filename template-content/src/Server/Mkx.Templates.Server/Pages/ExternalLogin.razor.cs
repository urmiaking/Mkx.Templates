using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Identity;
using Mkx.Templates.Application.Services.Abstractions;
using Mkx.Templates.Sdk.Server.Domain.Identity;
using Mkx.Templates.Server.Services;
using Mkx.Templates.Shared.Routes;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace Mkx.Templates.Server.Pages;

public partial class ExternalLogin
{
    public const string LoginCallbackAction = "LoginCallback";

    private string? _message;

    [CascadingParameter]
    private HttpContext HttpContext { get; set; } = default!;

    [SupplyParameterFromQuery]
    private string? RemoteError { get; set; }

    [SupplyParameterFromQuery]
    private string? ReturnUrl { get; set; }

    [SupplyParameterFromQuery]
    private string? Action { get; set; }

    [Inject] private SignInManager<AppUser> SignInManager { get; set; } = default!;
    [Inject] private UserManager<AppUser> UserManager { get; set; } = default!;
    [Inject] private RoleManager<AppRole> RoleManager { get; set; } = default!;
    [Inject] private IAccountService AccountService { get; set; } = default!;
    [Inject] private IdentityRedirectManager RedirectManager { get; set; } = default!;
    [Inject] private ILogger<ExternalLogin> Logger { get; set; } = default!;

    protected override async Task OnInitializedAsync()
    {
        if (RemoteError is not null)
        {
            _message = $"خطا: {RemoteError}";
            return;
        }

        var info = await SignInManager.GetExternalLoginInfoAsync();
        if (info is null)
        {
            _message = "خطا: مشکلی در بارگیری اطلاعات پیش آمد";
            return;
        }

        if (HttpMethods.IsGet(HttpContext.Request.Method))
        {
            if (Action == LoginCallbackAction)
            {
                await OnLoginCallbackAsync(info);
                return;
            }

            RedirectManager.RedirectTo(ClientRoutes.Accounts.Login);
        }
    }

    private async Task OnLoginCallbackAsync(ExternalLoginInfo externalLoginInfo)
    {
        // Sign in the user with this external login provider if the user already has a login.
        var signinResult = await SigninAsync(externalLoginInfo);
        if (signinResult.Succeeded)
        {
            RedirectManager.RedirectTo(ReturnUrl);
        }
        else if (signinResult.RequiresTwoFactor)
        {
            RedirectManager.RedirectTo(
                "Account/LoginWith2fa",
                new() { ["returnUrl"] = ReturnUrl, ["rememberMe"] = false });
        }
        else if (signinResult.IsLockedOut)
        {
            RedirectManager.RedirectTo(ClientRoutes.Accounts.Lockout);
        }
        else if (signinResult.IsNotAllowed)
        {
            _message = "خطا: ورود به این حساب کاربری مجاز نیست";
        }
        else
        {
            // If the user does not have an account, then create a new account...
            var createResult = await CreateAccountAsync(externalLoginInfo);
            if (createResult.Succeeded)
            {
                signinResult = await SigninAsync(externalLoginInfo);
                if (signinResult.Succeeded)
                {
                    RedirectManager.RedirectTo(ReturnUrl);
                }
                else if (signinResult.RequiresTwoFactor)
                {
                    RedirectManager.RedirectTo(
                        "Account/LoginWith2fa",
                        new() { ["returnUrl"] = ReturnUrl, ["rememberMe"] = false });
                }
                else if (signinResult.IsLockedOut)
                {
                    RedirectManager.RedirectTo(ClientRoutes.Accounts.Lockout);
                }
                else if (signinResult.IsNotAllowed)
                {
                    _message = "خطا: ورود به این حساب کاربری مجاز نیست";
                }
            }
        }
    }

    private async Task<IdentityResult> CreateAccountAsync(ExternalLoginInfo externalLoginInfo)
    {
        var principal = externalLoginInfo.Principal;

        var verifiedPhoneNumber = GetVerifiedClaim(
            principal,
            JwtRegisteredClaimNames.PhoneNumber,
            JwtRegisteredClaimNames.PhoneNumberVerified);
        var verifiedEmail = GetVerifiedClaim(
            principal,
            JwtRegisteredClaimNames.Email,
            JwtRegisteredClaimNames.EmailVerified);

        var username = GetUsername(principal);

        if (string.IsNullOrEmpty(username))
        {
            Logger.LogError(
                "{LoginProvider} provider did not provide a valid verified identifier for username.",
                externalLoginInfo.LoginProvider);

            _message = "خطا: ورود با مشکل مواجه شد لطفا دوباره امتحان کنید";
            return IdentityResult.Failed();
        }

        var existingUser = await UserManager.FindByNameAsync(username);
        if (existingUser is null && !string.IsNullOrEmpty(verifiedEmail))
        {
            existingUser = await UserManager.FindByEmailAsync(verifiedEmail);
        }
        if (existingUser is null && !string.IsNullOrEmpty(verifiedPhoneNumber))
        {
            existingUser = await AccountService.FindUserByPhoneNumberAsync(verifiedPhoneNumber);
        }

        if (existingUser is not null)
        {
            Logger.LogWarning(
                "Blocked automatic external account linking for {LoginProvider} because a local account already exists.",
                externalLoginInfo.LoginProvider);

            _message = "خطا: حسابی با این مشخصات از قبل وجود دارد. لطفاً ابتدا با حساب داخلی وارد شوید و سپس از بخش حساب‌های متصل، این سرویس را به حساب خود متصل کنید.";
            return IdentityResult.Failed();
        }

        var givenName = principal.FindFirst(JwtRegisteredClaimNames.GivenName)?.Value;
        var familyName = principal.FindFirst(JwtRegisteredClaimNames.FamilyName)?.Value;

        if (string.IsNullOrEmpty(givenName) || string.IsNullOrEmpty(familyName))
        {
            Logger.LogError(
                "{LoginProvider} provider did not provide valid givenName and familyName claims.",
                externalLoginInfo.LoginProvider);

            _message = "خطا: ورود با مشکل مواجه شد لطفا دوباره امتحان کنید";
            return IdentityResult.Failed();
        }

        var newUser = new AppUser($"{givenName} {familyName}", username);

        var createResult = await UserManager.CreateAsync(newUser);
        if (!createResult.Succeeded)
        {
            _message = $"خطا: {string.Join(",", createResult.Errors.Select(error => error.Description))}";
            return createResult;
        }

        var addLoginResult = await UserManager.AddLoginAsync(newUser, externalLoginInfo);
        if (!addLoginResult.Succeeded)
        {
            _message = $"خطا: {string.Join(",", addLoginResult.Errors.Select(error => error.Description))}";
        }

        return addLoginResult;
    }

    private static string? GetUsername(ClaimsPrincipal principal)
    {
        var phoneNumber = GetVerifiedClaim(
            principal,
            JwtRegisteredClaimNames.PhoneNumber,
            JwtRegisteredClaimNames.PhoneNumberVerified);
        if (!string.IsNullOrEmpty(phoneNumber))
            return phoneNumber;

        var emailAddress = GetVerifiedClaim(
            principal,
            JwtRegisteredClaimNames.Email,
            JwtRegisteredClaimNames.EmailVerified);
        if (!string.IsNullOrEmpty(emailAddress))
            return emailAddress;

        return null;
    }

    private static string? GetVerifiedClaim(ClaimsPrincipal principal, string valueClaimType, string verifiedClaimType)
    {
        var value = principal.FindFirst(valueClaimType)?.Value;
        var verifiedValue = principal.FindFirst(verifiedClaimType)?.Value;
        return !string.IsNullOrEmpty(value) && bool.TryParse(verifiedValue, out var isVerified) && isVerified
            ? value
            : null;
    }

    private async Task<SignInResult> SigninAsync(ExternalLoginInfo externalLoginInfo)
    {
        return await SignInManager.ExternalLoginSignInAsync(externalLoginInfo.LoginProvider,
                                                            externalLoginInfo.ProviderKey,
                                                            isPersistent: false,
                                                            bypassTwoFactor: false);
    }
}
