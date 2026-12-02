using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Mkx.Templates.Sdk.Shared.Attributes;
using Mkx.Templates.Shared.Abstractions;
using Mkx.Templates.Shared.DTOs.Logging;

namespace Mkx.Templates.Infrastructure.Logging;

[ScopedService]
public sealed class SqlSystemLogService(IConfiguration configuration) : ISystemLogService
{
    private const string Source = """TRY_CONVERT(xml, [Properties]).value('(/properties/property[@key="SourceContext"]/text())[1]', 'nvarchar(512)')""";
    private const string Filter = $"""
        (@from IS NULL OR [TimeStamp] >= @from)
        AND (@search IS NULL OR [Id] = @searchId OR CHARINDEX(@search, [Message]) > 0
            OR CHARINDEX(@search, [Exception]) > 0 OR CHARINDEX(@search, {Source}) > 0)
        """;
    private bool Enabled => configuration.GetValue<bool>("Logging:UseSqlStore");

    public async Task<SystemLogPage> GetAllAsync(SystemLogFilter filter, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enabled) return new(false, [], []);

        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT [Level], COUNT(*) FROM [dbo].[Logs] WHERE {Filter} GROUP BY [Level];
            SELECT [Id], [TimeStamp], [Level], LEFT([Message], 700), {Source}
            FROM [dbo].[Logs]
            WHERE {Filter} AND (@level IS NULL OR [Level] = @level)
            ORDER BY [TimeStamp] DESC, [Id] DESC
            OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;
            """;
        var search = string.IsNullOrWhiteSpace(filter.Search) ? null : filter.Search.Trim();
        // The default Serilog datetime column preserves the server's wall-clock time.
        command.Parameters.Add("@from", SqlDbType.DateTime).Value =
            filter.Hours == 0 ? DBNull.Value : DateTime.Now.AddHours(-filter.Hours);
        command.Parameters.Add("@search", SqlDbType.NVarChar, 200).Value = (object?)search ?? DBNull.Value;
        command.Parameters.Add("@searchId", SqlDbType.Int).Value = int.TryParse(search, out var id) ? id : DBNull.Value;
        command.Parameters.Add("@level", SqlDbType.NVarChar, 16).Value =
            string.IsNullOrEmpty(filter.Level) ? DBNull.Value : filter.Level;
        command.Parameters.Add("@skip", SqlDbType.Int).Value = filter.Skip;
        command.Parameters.Add("@take", SqlDbType.Int).Value = filter.Take;

        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var levels = new List<SystemLogLevelCount>();
            while (await reader.ReadAsync(cancellationToken))
                levels.Add(new(ReadText(reader, 0), reader.GetInt32(1)));

            await reader.NextResultAsync(cancellationToken);
            var entries = new List<SystemLogSummary>(filter.Take);
            while (await reader.ReadAsync(cancellationToken))
                entries.Add(ReadSummary(reader));

            return new(true, entries, levels);
        }
        catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
        {
            // SqlClient can report an interrupted command as SqlException instead of cancellation.
            // The caller has already cancelled; never turn that into a diagnostic error or retry.
            throw new OperationCanceledException("The SQL log read was cancelled.", ex, cancellationToken);
        }
        catch (SqlException ex) when (ex.Number == 208)
        {
            // Before the sink creates its table, there are no persisted events.
            return new(true, [], []);
        }
    }

    public async Task<SystemLogDetail?> GetAsync(int id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enabled) return null;

        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT [Id], [TimeStamp], [Level], [Message], {Source},
                [MessageTemplate], [Exception], CONVERT(nvarchar(max), [Properties])
            FROM [dbo].[Logs] WHERE [Id] = @id;
            """;
        command.Parameters.Add("@id", SqlDbType.Int).Value = id;

        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) return null;
            return new(ReadSummary(reader), ReadText(reader, 5), ReadText(reader, 6), ReadText(reader, 7));
        }
        catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
        {
            // SqlClient can report an interrupted command as SqlException instead of cancellation.
            // The caller has already cancelled; never turn that into a diagnostic error or retry.
            throw new OperationCanceledException("The SQL log read was cancelled.", ex, cancellationToken);
        }
        catch (SqlException ex) when (ex.Number == 208)
        {
            return null;
        }
    }

    private SqlConnection OpenConnection() => new(configuration.GetConnectionString("Mkx.Templates"));

    private static SystemLogSummary ReadSummary(SqlDataReader reader) => new(
        reader.GetInt32(0),
        reader.IsDBNull(1) ? null : reader.GetDateTime(1),
        ReadText(reader, 2),
        ReadText(reader, 3) ?? "",
        ReadText(reader, 4));

    private static string? ReadText(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
