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
    private bool Enabled => configuration.GetValue<bool>("Logging:UseSqlStore");

    public async Task<SystemLogPage> GetAllAsync(SystemLogFilter filter, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enabled) return new(false, [], []);

        var query = SqlSystemLogQueryBuilder.BuildGetAll(filter);
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = query.Sql;
        foreach (var parameter in query.Parameters)
            command.Parameters.Add(parameter);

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

        var query = SqlSystemLogQueryBuilder.BuildGetById(id);
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = query.Sql;
        foreach (var parameter in query.Parameters)
            command.Parameters.Add(parameter);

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
        NullIfEmpty(ReadText(reader, 4)));

    private static string? ReadText(SqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrEmpty(value) ? null : value;
}
