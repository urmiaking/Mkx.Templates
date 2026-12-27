using Microsoft.Data.SqlClient;

namespace Mkx.Templates.Sdk.Server.Api.Logging;

/// <summary>
/// Idempotently upgrades the Serilog <c>[dbo].[Logs]</c> table with a dedicated
/// <c>[SourceContext]</c> column and covering non-clustered indexes.
/// </summary>
public static class SqlLogSchemaInitializer
{
    public const string TimeStampIndexName = "IX_Logs_TimeStamp_Id";
    public const string LevelTimeStampIndexName = "IX_Logs_Level_TimeStamp_Id";
    private const int DefaultDdlCommandTimeoutSeconds = 300;

    /// <summary>
    /// Idempotent T-SQL script that:
    /// 1. Adds <c>[SourceContext] NVARCHAR(512) NULL</c> if missing (metadata-only on existing tables).
    /// 2. Ensures <c>[Level]</c> is indexable (<c>NVARCHAR(128) NULL</c>) if a legacy table used <c>NVARCHAR(MAX)</c>.
    /// 3. Creates covering indexes on <c>([TimeStamp] DESC, [Id] DESC) INCLUDE ([Level])</c>
    ///    and <c>([Level], [TimeStamp] DESC, [Id] DESC)</c> when missing.
    /// Uses <c>WITH (ONLINE = ON)</c> on Enterprise, Developer, and Azure SQL editions
    /// (<c>EngineEdition IN (3, 5, 8)</c>) to avoid blocking live log writes during index builds on large tables,
    /// and falls back to standard index creation on Express/Standard editions.
    /// </summary>
    public const string EnsureSchemaSql = """
        IF OBJECT_ID(N'[dbo].[Logs]', N'U') IS NOT NULL
        BEGIN
            IF COL_LENGTH(N'dbo.Logs', N'SourceContext') IS NULL
            BEGIN
                ALTER TABLE [dbo].[Logs] ADD [SourceContext] NVARCHAR(512) NULL;
            END;

            IF EXISTS (
                SELECT 1
                FROM sys.columns
                WHERE object_id = OBJECT_ID(N'[dbo].[Logs]')
                  AND name = N'Level'
                  AND max_length = -1
            )
            BEGIN
                ALTER TABLE [dbo].[Logs] ALTER COLUMN [Level] NVARCHAR(128) NULL;
            END;

            DECLARE @onlineOption NVARCHAR(32) = CASE
                WHEN CAST(SERVERPROPERTY('EngineEdition') AS INT) IN (3, 5, 8) THEN N' WITH (ONLINE = ON)'
                ELSE N''
            END;
            DECLARE @sql NVARCHAR(MAX);

            IF NOT EXISTS (
                SELECT 1
                FROM sys.indexes
                WHERE object_id = OBJECT_ID(N'[dbo].[Logs]')
                  AND name = N'IX_Logs_TimeStamp_Id'
            )
            BEGIN
                SET @sql = N'CREATE NONCLUSTERED INDEX [IX_Logs_TimeStamp_Id] ON [dbo].[Logs] ([TimeStamp] DESC, [Id] DESC) INCLUDE ([Level])' + @onlineOption + N';';
                EXEC sp_executesql @sql;
            END;

            IF NOT EXISTS (
                SELECT 1
                FROM sys.indexes
                WHERE object_id = OBJECT_ID(N'[dbo].[Logs]')
                  AND name = N'IX_Logs_Level_TimeStamp_Id'
            )
            BEGIN
                SET @sql = N'CREATE NONCLUSTERED INDEX [IX_Logs_Level_TimeStamp_Id] ON [dbo].[Logs] ([Level], [TimeStamp] DESC, [Id] DESC)' + @onlineOption + N';';
                EXEC sp_executesql @sql;
            END;
        END;
        """;

    public static void EnsureSchema(string connectionString, int commandTimeoutSeconds = DefaultDdlCommandTimeoutSeconds)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = EnsureSchemaSql;
        command.CommandTimeout = commandTimeoutSeconds;
        command.ExecuteNonQuery();
    }

    public static async Task EnsureSchemaAsync(
        string connectionString,
        CancellationToken cancellationToken = default,
        int commandTimeoutSeconds = DefaultDdlCommandTimeoutSeconds)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = EnsureSchemaSql;
        command.CommandTimeout = commandTimeoutSeconds;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
