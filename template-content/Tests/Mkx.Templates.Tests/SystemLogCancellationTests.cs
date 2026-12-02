using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Mkx.Templates.Infrastructure.Logging;
using Mkx.Templates.Sdk.Server.Api.Middlewares;
using Mkx.Templates.Shared.DTOs.Logging;

namespace Mkx.Templates.Tests;

public sealed class SystemLogCancellationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelledReadsStopBeforeOpeningSqlConnection(bool list)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Logging:UseSqlStore"] = "true",
            ["ConnectionStrings:Mkx.Templates"] = "invalid connection string"
        }).Build();
        var service = new SqlSystemLogService(configuration);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            if (list) await service.GetAllAsync(new SystemLogFilter(), cancellation.Token);
            else await service.GetAsync(1, cancellation.Token);
        });
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task MiddlewareOnlyIgnoresCancellationWhenRequestWasAborted(bool aborted, int errorCount)
    {
        using var cancellation = new CancellationTokenSource();
        if (aborted) cancellation.Cancel();
        var context = new DefaultHttpContext { RequestAborted = cancellation.Token };
        using var response = new MemoryStream();
        context.Response.Body = response;
        var logger = new RecordingLogger();
        var middleware = new TestMiddleware(logger, _ => throw new OperationCanceledException(cancellation.Token));

        await middleware.Invoke(context);

        Assert.Equal(errorCount, logger.Errors);
        if (!aborted) Assert.Equal(500, context.Response.StatusCode);
    }

    private sealed class TestMiddleware(ILogger logger, RequestDelegate next) : ExceptionHandlerMiddlewareBase(logger, next)
    {
        public override (HttpStatusCode code, string message) GetResponse(Exception exception)
            => (HttpStatusCode.InternalServerError, "{}");
    }

    private sealed class RecordingLogger : ILogger
    {
        public int Errors { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error) Errors++;
        }
    }
}
