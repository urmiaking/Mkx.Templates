using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Mkx.Templates.Sdk.Server.Api.Logging;

/// <summary>
/// Out-of-band, resumable, idempotent background worker that backfills
/// <c>[dbo].[Logs].[SourceContext]</c> from <c>[Properties]</c> XML for historical rows
/// in bounded batches without locking the table.
/// Rows without a <c>SourceContext</c> property are populated with empty string (<c>N''</c>)
/// so they are distinguished from un-backfilled historical rows (<c>NULL</c>).
/// </summary>
public sealed class SqlLogSourceContextBackfillService(
    IConfiguration configuration,
    ILogger<SqlLogSourceContextBackfillService> logger) : BackgroundService
{
    public const int DefaultBatchSize = 1000;
    public static readonly TimeSpan DefaultBatchDelay = TimeSpan.FromMilliseconds(100);
    private const int MaxConsecutiveErrors = 5;

    public const string BackfillBatchSql = """
        WITH Batch AS (
            SELECT TOP (@batchSize) [Id], [SourceContext], [Properties]
            FROM [dbo].[Logs]
            WHERE [Id] > @lastId AND [SourceContext] IS NULL
            ORDER BY [Id] ASC
        )
        UPDATE Batch
        SET [SourceContext] = COALESCE(
            TRY_CONVERT(xml, [Properties]).value('(/properties/property[@key="SourceContext"]/text())[1]', 'nvarchar(512)'),
            N''
        )
        OUTPUT inserted.[Id];
        """;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue<bool>("Logging:UseSqlStore"))
            return;

        var connectionString = configuration.GetConnectionString("Mkx.Templates");
        if (string.IsNullOrWhiteSpace(connectionString))
            return;

        // Yield immediately so backfill runs outside the critical startup path.
        await Task.Yield();

        try
        {
            var totalUpdated = await RunBackfillAsync(
                connectionString,
                DefaultBatchSize,
                DefaultBatchDelay,
                stoppingToken);

            if (totalUpdated > 0)
                logger.LogInformation("Backfilled SourceContext for {RowCount} historical log rows.", totalUpdated);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown; progress is persisted per batch and resumes automatically on next start.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SourceContext background backfill stopped early; historical rows remain searchable via temporary fallback.");
        }
    }

    public static async Task<int> RunBackfillAsync(
        string connectionString,
        int batchSize = DefaultBatchSize,
        TimeSpan? batchDelay = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(batchSize, 0);
        var delay = batchDelay ?? DefaultBatchDelay;
        var lastId = 0;
        var totalUpdated = 0;
        var consecutiveErrors = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var (updatedCount, maxId) = await BackfillNextBatchAsync(
                    connectionString, lastId, batchSize, cancellationToken);

                consecutiveErrors = 0;
                totalUpdated += updatedCount;

                if (updatedCount == 0)
                    break;

                lastId = maxId;

                if (updatedCount < batchSize)
                    break;

                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cancellationToken);
            }
            catch (SqlException ex) when (ex.Number is 207 or 208)
            {
                // 208 = [dbo].[Logs] table not created yet; 207 = [SourceContext] column not added yet.
                break;
            }
            catch (SqlException) when (!cancellationToken.IsCancellationRequested && ++consecutiveErrors < MaxConsecutiveErrors)
            {
                await Task.Delay(TimeSpan.FromSeconds(consecutiveErrors), cancellationToken);
            }
        }

        return totalUpdated;
    }

    public static async Task<(int UpdatedCount, int MaxId)> BackfillNextBatchAsync(
        string connectionString,
        int lastId,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = BackfillBatchSql;
        command.Parameters.Add("@batchSize", SqlDbType.Int).Value = batchSize;
        command.Parameters.Add("@lastId", SqlDbType.Int).Value = lastId;

        var count = 0;
        var maxId = lastId;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            count++;
            var id = reader.GetInt32(0);
            if (id > maxId)
                maxId = id;
        }

        return (count, maxId);
    }
}
