using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Mkx.Templates.Sdk.Server.Api.Logging;
using Serilog;

namespace Mkx.Templates.Sdk.Server.Api.Extensions;

public static class HostBuilderExtensions
{
    extension(IHostBuilder hostBuilder)
    {
        public void ConfigureSerilog()
        {
            var sqlSink = new DeferredSqlLogSink();
            hostBuilder.ConfigureServices((context, services) =>
            {
                services.AddSingleton(sqlSink);
                if (context.Configuration.GetValue<bool>("Logging:UseSqlStore"))
                    services.AddHostedService<SqlLogSourceContextBackfillService>();
            });
            hostBuilder.UseSerilog((context, configuration) =>
            {
                configuration
                    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
                    .MinimumLevel.Override("System", Serilog.Events.LogEventLevel.Warning)
                    .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
                    .ReadFrom.Configuration(context.Configuration)
                    .Enrich.FromLogContext()
                    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}");
                if (context.Configuration.GetValue<bool>("Logging:UseSqlStore"))
                    configuration.WriteTo.Sink(sqlSink);
            });
        }
    }
}
