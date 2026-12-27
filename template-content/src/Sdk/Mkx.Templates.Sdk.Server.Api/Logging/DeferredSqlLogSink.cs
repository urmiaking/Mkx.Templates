using System.Data;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Sinks.MSSqlServer;

namespace Mkx.Templates.Sdk.Server.Api.Logging;

public sealed class DeferredSqlLogSink : ILogEventSink, IDisposable
{
    public const int SourceContextMaxLength = 512;
    private const string SourceContextPropertyName = "SourceContext";

    private Logger? _logger;

    public static ColumnOptions CreateColumnOptions()
    {
        var columnOptions = new ColumnOptions
        {
            AdditionalColumns =
            [
                new SqlColumn(SourceContextPropertyName, SqlDbType.NVarChar, allowNull: true, dataLength: SourceContextMaxLength)
            ]
        };
        columnOptions.Level.DataLength = 128;
        return columnOptions;
    }

    // Attach after migrations so the sink can provision the standard table in a new database.
    public void Start(string connectionString, Action onPersisted)
    {
        var sqlSink = new MSSqlServerSink(
            connectionString,
            new MSSqlServerSinkOptions
            {
                SchemaName = "dbo",
                TableName = "Logs",
                AutoCreateSqlTable = true
            },
            columnOptions: CreateColumnOptions());

        // Idempotently add [SourceContext] on existing databases and create covering indexes.
        SqlLogSchemaInitializer.EnsureSchema(connectionString);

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

    public static LogEvent NormalizeSourceContext(LogEvent logEvent)
    {
        if (logEvent.Properties.TryGetValue(SourceContextPropertyName, out var existing))
        {
            if (existing is ScalarValue { Value: string text })
            {
                if (text.Length <= SourceContextMaxLength)
                    return logEvent;

                return CloneWithSourceContext(logEvent, text[..SourceContextMaxLength]);
            }

            if (existing is not ScalarValue { Value: null })
            {
                var rendered = existing.ToString();
                if (rendered.Length <= SourceContextMaxLength)
                    return logEvent;

                return CloneWithSourceContext(logEvent, rendered[..SourceContextMaxLength]);
            }
        }

        // Store empty string for new events without SourceContext so they are distinguished
        // from historical un-backfilled rows (NULL) and never trigger XML XQuery fallback.
        return CloneWithSourceContext(logEvent, string.Empty);
    }

    private static LogEvent CloneWithSourceContext(LogEvent source, string sourceContext)
    {
        var properties = new List<LogEventProperty>(source.Properties.Count + 1);
        foreach (var pair in source.Properties)
        {
            if (!string.Equals(pair.Key, SourceContextPropertyName, StringComparison.Ordinal))
                properties.Add(new LogEventProperty(pair.Key, pair.Value));
        }

        properties.Add(new LogEventProperty(SourceContextPropertyName, new ScalarValue(sourceContext)));
        return new LogEvent(
            source.Timestamp,
            source.Level,
            source.Exception,
            source.MessageTemplate,
            properties,
            source.TraceId ?? default,
            source.SpanId ?? default);
    }

    private sealed class NotifyingBatchSink(MSSqlServerSink sqlSink, Action onPersisted) : IBatchedLogEventSink, IDisposable
    {
        public async Task EmitBatchAsync(IReadOnlyCollection<LogEvent> batch)
        {
            var normalized = new List<LogEvent>(batch.Count);
            foreach (var logEvent in batch)
                normalized.Add(NormalizeSourceContext(logEvent));

            await sqlSink.EmitBatchAsync(normalized);
            onPersisted();
        }

        public Task OnEmptyBatchAsync() => sqlSink.OnEmptyBatchAsync();

        public void Dispose() => sqlSink.Dispose();
    }
}
