using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mkx.Templates.Sdk.Server.Api.Logging;

namespace Mkx.Templates.Sdk.Server.Api.Extensions;

public static class WebApplicationExtensions
{
    extension(WebApplication app)
    {
        public WebApplication ConfigureSqlSerilog(Action onPersisted)
        {
            var connectionString = app.Configuration.GetConnectionString("Mkx.Templates")!;
            app.Services.GetRequiredService<DeferredSqlLogSink>().Start(connectionString, onPersisted);
            app.Logger.LogInformation("SQL log storage initialized.");

            return app;
        }
    }
}
