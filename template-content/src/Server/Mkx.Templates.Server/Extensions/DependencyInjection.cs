using Microsoft.AspNetCore.Authentication.Cookies;
using Mkx.Templates.Application.Abstractions;
using Mkx.Templates.Application.Services;
using Mkx.Templates.Infrastructure.Auditing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Mkx.Templates.Sdk.Server.Api.Extensions;
using Mkx.Templates.Sdk.Server.Shared.Authorization;
using Mkx.Templates.Sdk.Shared.Extensions;
using Mkx.Templates.Server.Common;
using Mkx.Templates.Server.Services;
using Mkx.Templates.Shared.Authorization;
using Mkx.Templates.Shared.Utilities;

namespace Mkx.Templates.Server.Extensions;

public static class DependencyInjection
{
    extension(IServiceCollection services)
    {
        internal IServiceCollection AddServer(IConfiguration configuration)
        {
            services.AddSingleton<LoginCaptchaService>();
            services.AddScoped<PushSubscriptionService>();
            services.AddScoped<IWebPushSender, WebPushSender>();
            services.AddControllers(configuration)
                .AddComponents()
                .AddSwagger()
                .AddCache()
                .AddAuth(configuration)
                .AddAuthOptions(configuration)
                .AddOidcProviderOptions(configuration)
                .AddHostingSecurity(configuration)
                .DiscoverServices()
                .AddSignalRServer();

            return services;
        }

        internal IServiceCollection AddComponents()
        {
            services
                .AddRazorComponents()
                .AddInteractiveServerComponents()
                .AddInteractiveWebAssemblyComponents();

            return services;
        }

        internal IServiceCollection AddAuth(IConfiguration configuration)
        {
            services.AddSingleton<IAuthorizationPolicyProvider, AuthorizationPolicyProvider>();
            services.AddSingleton<IApplicationPolicyProvider, AppPolicyProvider>();
            services.AddCascadingAuthenticationState();
            services.AddScoped<AuthenticationStateProvider, PersistingRevalidatingAuthenticationStateProvider>();

            var authBuilder = services.AddAuthentication(options =>
            {
                options.DefaultScheme = IdentityConstants.ApplicationScheme;
                options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
            });

            authBuilder.AddOidcProviders(configuration);

            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, config =>
            {
                config.ExpireTimeSpan = TimeSpan.FromDays(90);
                config.SlidingExpiration = true;

                config.Cookie.Name = "Mkx.Templates_Auth_Cookie";

                var defaultEvents = config.Events;

                config.Events = new CookieAuthenticationEvents
                {
                    OnValidatePrincipal = defaultEvents.OnValidatePrincipal,
                    OnRedirectToLogin = ctx =>
                    {
                        if (ctx.Request.Path.StartsWithSegments("/api"))
                        {
                            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            return Task.CompletedTask;
                        }
                        return defaultEvents.OnRedirectToLogin(ctx);
                    },
                    OnRedirectToAccessDenied = ctx =>
                    {
                        if (ctx.Request.Path.StartsWithSegments("/api"))
                        {
                            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                            return Task.CompletedTask;
                        }
                        return defaultEvents.OnRedirectToAccessDenied(ctx);
                    }
                };
            });

            services.Configure<IdentityOptions>(options =>
            {
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequiredLength = PasswordRequirements.MinimumLength;
                options.Password.RequiredUniqueChars = PasswordRequirements.MinimumUniqueCharacters;

                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.AllowedForNewUsers = true;

                options.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._@+";
                options.User.RequireUniqueEmail = false;
            });

            services.Configure<IdentityPasskeyOptions>(options =>
            {
                options.ResidentKeyRequirement = "required";
            });

            services.ConfigureOptions<ConfigureSecurityStampOptions>();

            return services;
        }

        internal IServiceCollection AddAuthOptions(IConfiguration configuration)
        {
            var loginSection = configuration.GetSection("Authentication:LoginOptions");

            services.Configure<LoginOptions>(loginSection);

            return services;
        }

        internal IServiceCollection AddOidcProviderOptions(IConfiguration configuration)
        {
            services.Configure<List<OidcDescriptor>>(
                configuration.GetSection("Authentication:ExternalProviders"));

            return services;
        }

        internal IServiceCollection AddSignalRServer()
        {
            services.AddSingleton<SystemLogFeed>();
            services.AddHostedService(services => services.GetRequiredService<SystemLogFeed>());
            services.AddSingleton<AuditTrailFeed>();
            services.AddSingleton<IAuditChangeNotifier>(services => services.GetRequiredService<AuditTrailFeed>());
            services.AddHostedService(services => services.GetRequiredService<AuditTrailFeed>());
            services.AddSignalR(options =>
            {
                options.EnableDetailedErrors = false;
                options.MaximumReceiveMessageSize = 102400;
                options.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
                options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            });

            return services;
        }
    }
}
