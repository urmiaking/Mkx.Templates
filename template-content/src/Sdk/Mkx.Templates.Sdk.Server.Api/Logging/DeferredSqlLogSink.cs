using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Sinks.MSSqlServer;

namespace Mkx.Templates.Sdk.Server.Api.Logging;

internal sealed class DeferredSqlLogSink : ILogEventSink, IDisposable
{
    private Logger? _logger;

    // Attach after migrations so the sink can provision the standard table in a new database.
    public void Start(string connectionString, Action onPersisted)
    {
        var sqlSink = new MSSqlServerSink(connectionString, new MSSqlServerSinkOptions
        {
            SchemaName = "dbo",
            TableName = "Logs",
            AutoCreateSqlTable = true
        });
        var logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.Sink(new NotifyingBatchSink(sqlSink, onPersisted), new Serilog.Configuration.BatchingOptions
            {
                BatchSizeLimit = MSSqlServerSink.DefaultBatchPostingLimit,
                BufferingTimeLimit = TimeSpan.FromMilliseconds(250),
                EagerlyEmitFirstEvent = true
            })
            .CreateLogger();
        if (Interlocked.CompareExchange(ref _logger, logger, null) is not null)
            logger.Dispose();
    }

    public void Emit(LogEvent logEvent) => Volatile.Read(ref _logger)?.Write(logEvent);

    public void Dispose() => Interlocked.Exchange(ref _logger, null)?.Dispose();

    private sealed class NotifyingBatchSink(MSSqlServerSink sqlSink, Action onPersisted) : IBatchedLogEventSink, IDisposable
    {
        public async Task EmitBatchAsync(IReadOnlyCollection<LogEvent> batch)
        {
            await sqlSink.EmitBatchAsync(batch);
            onPersisted();
        }

        public Task OnEmptyBatchAsync() => sqlSink.OnEmptyBatchAsync();

        public void Dispose() => sqlSink.Dispose();
    }
}
