using System.Data;
using Mkx.Templates.Infrastructure.Logging;
using Mkx.Templates.Sdk.Server.Api.Logging;
using Mkx.Templates.Shared.DTOs.Logging;
using Serilog.Events;
using Serilog.Parsing;

namespace Mkx.Templates.Tests;

public sealed class SqlSystemLogQueryBuilderTests
{
    [Fact]
    public void BrowseQueryWithTimeWindowAndLevelGeneratesSargablePredicatesWithoutCatchAlls()
    {
        var now = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Unspecified);
        var query = SqlSystemLogQueryBuilder.BuildGetAll(
            new SystemLogFilter(Skip: 25, Take: 50, Search: null, Level: "Error", Hours: 24),
            now);

        Assert.DoesNotContain("@from IS NULL", query.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@level IS NULL", query.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("#matches", query.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WHERE [TimeStamp] >= @from", query.Sql);
        Assert.Contains("WHERE [Level] = @level AND [TimeStamp] >= @from", query.Sql);
        Assert.Contains("WITH PageIds AS", query.Sql);
        Assert.Contains("WHEN l.[SourceContext] IS NOT NULL THEN l.[SourceContext]", query.Sql);

        var fromParam = Assert.Single(query.Parameters, p => p.ParameterName == "@from");
        Assert.Equal(now.AddHours(-24), fromParam.Value);
        var levelParam = Assert.Single(query.Parameters, p => p.ParameterName == "@level");
        Assert.Equal("Error", levelParam.Value);
        Assert.DoesNotContain(query.Parameters, p => p.ParameterName is "@searchPattern" or "@searchId");
    }

    [Fact]
    public void BrowseQueryWithAllTimeAndNoLevelOmitsOptionalPredicates()
    {
        var query = SqlSystemLogQueryBuilder.BuildGetAll(
            new SystemLogFilter(Skip: 0, Take: 25, Search: "   ", Level: null, Hours: 0));

        Assert.DoesNotContain("WHERE", query.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(query.Parameters, p => p.ParameterName is "@from" or "@level" or "@searchPattern" or "@searchId");
        Assert.Contains(query.Parameters, p => p.ParameterName == "@skip" && (int)p.Value! == 0);
        Assert.Contains(query.Parameters, p => p.ParameterName == "@take" && (int)p.Value! == 25);
    }

    [Fact]
    public void SearchQueryMaterializesMatchesOnceAndGatesXmlFallbackOnNullSourceContext()
    {
        var query = SqlSystemLogQueryBuilder.BuildGetAll(
            new SystemLogFilter(Skip: 0, Take: 25, Search: "Order_Service 100%[a]\\b", Level: "Warning", Hours: 24));

        Assert.Contains("CREATE TABLE #matches", query.Sql);
        Assert.Contains("INSERT INTO #matches ([Id], [TimeStamp], [Level])", query.Sql);
        // Raw string literals carry the checkout's line endings; verify SQL shape
        // identically on Windows and Linux.
        var normalizedSql = query.Sql.ReplaceLineEndings("\n");
        Assert.Contains("FROM #matches\nGROUP BY [Level];", normalizedSql);
        Assert.Contains("FROM #matches\n    WHERE [Level] = @level", normalizedSql);
        Assert.Contains("DROP TABLE #matches;", query.Sql);

        // Only the single INSERT INTO #matches scans [dbo].[Logs] with search predicates.
        Assert.Equal(1, CountOccurrences(query.Sql, "[Message] LIKE @searchPattern"));
        Assert.Contains("""[SourceContext] LIKE @searchPattern ESCAPE N'\'""", query.Sql);
        Assert.Contains("[SourceContext] IS NULL AND [Properties] IS NOT NULL AND TRY_CONVERT(xml, [Properties])", query.Sql);

        var searchParam = Assert.Single(query.Parameters, p => p.ParameterName == "@searchPattern");
        Assert.Equal(@"%Order\_Service 100\%\[a]\\b%", searchParam.Value);
        Assert.DoesNotContain(query.Parameters, p => p.ParameterName == "@searchId");
    }

    [Fact]
    public void NumericSearchIncludesExactIdMatch()
    {
        var query = SqlSystemLogQueryBuilder.BuildGetAll(
            new SystemLogFilter(Skip: 0, Take: 25, Search: " 42 ", Level: null, Hours: 0));

        Assert.Contains("[Id] = @searchId", query.Sql);
        var idParam = Assert.Single(query.Parameters, p => p.ParameterName == "@searchId");
        Assert.Equal(42, idParam.Value);
    }

    [Fact]
    public void GetByIdReadsSourceContextWithNullOnlyXmlFallbackAndKeepsProperties()
    {
        var query = SqlSystemLogQueryBuilder.BuildGetById(99);

        Assert.Contains("WHEN [SourceContext] IS NOT NULL THEN [SourceContext]", query.Sql);
        Assert.Contains("CONVERT(nvarchar(max), [Properties])", query.Sql);
        Assert.Contains("WHERE [Id] = @id;", query.Sql);
        var idParam = Assert.Single(query.Parameters, p => p.ParameterName == "@id");
        Assert.Equal(99, idParam.Value);
    }

    [Fact]
    public void DeferredSqlLogSinkConfiguresDedicatedSourceContextColumnAndPreservesProperties()
    {
        var options = DeferredSqlLogSink.CreateColumnOptions();

        var sourceColumn = Assert.Single(options.AdditionalColumns, c => c.ColumnName == "SourceContext");
        Assert.Equal(SqlDbType.NVarChar, sourceColumn.DataType);
        Assert.Equal(512, sourceColumn.DataLength);
        Assert.True(sourceColumn.AllowNull);
        Assert.Equal(128, options.Level.DataLength);
        Assert.Contains(Serilog.Sinks.MSSqlServer.StandardColumn.Properties, options.Store);
    }

    [Fact]
    public void NormalizeSourceContextDistinguishesNewEventsWithoutSourceContextFromHistoricalNulls()
    {
        var parser = new MessageTemplateParser();
        var template = parser.Parse("Test message");

        // New event with no SourceContext -> normalized to empty string without mutating original event.
        var withoutSource = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null, template, []);
        var normalizedWithoutSource = DeferredSqlLogSink.NormalizeSourceContext(withoutSource);
        Assert.DoesNotContain("SourceContext", withoutSource.Properties.Keys);
        Assert.Equal(string.Empty, ((ScalarValue)normalizedWithoutSource.Properties["SourceContext"]).Value);

        // New event with explicit null SourceContext -> normalized to empty string.
        var withNullSource = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Warning, null, template,
            [new LogEventProperty("SourceContext", new ScalarValue(null))]);
        var normalizedNull = DeferredSqlLogSink.NormalizeSourceContext(withNullSource);
        Assert.Equal(string.Empty, ((ScalarValue)normalizedNull.Properties["SourceContext"]).Value);

        // New event with normal SourceContext -> returned as-is (no unnecessary clone).
        var withSource = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Error, null, template,
            [new LogEventProperty("SourceContext", new ScalarValue("Mkx.Templates.Orders"))]);
        Assert.Same(withSource, DeferredSqlLogSink.NormalizeSourceContext(withSource));

        // Oversized SourceContext -> truncated to 512 chars.
        var longSource = new string('A', 600);
        var withLongSource = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Error, null, template,
            [new LogEventProperty("SourceContext", new ScalarValue(longSource))]);
        var normalizedLong = DeferredSqlLogSink.NormalizeSourceContext(withLongSource);
        var truncated = Assert.IsType<string>(((ScalarValue)normalizedLong.Properties["SourceContext"]).Value);
        Assert.Equal(512, truncated.Length);
    }

    [Fact]
    public void SchemaInitializerAndBackfillSqlMatchRequiredIndexesAndBatchingContract()
    {
        var schemaSql = SqlLogSchemaInitializer.EnsureSchemaSql;
        Assert.Contains("COL_LENGTH(N'dbo.Logs', N'SourceContext') IS NULL", schemaSql);
        Assert.Contains("ADD [SourceContext] NVARCHAR(512) NULL", schemaSql);
        Assert.Contains("ON [dbo].[Logs] ([TimeStamp] DESC, [Id] DESC) INCLUDE ([Level])", schemaSql);
        Assert.Contains("ON [dbo].[Logs] ([Level], [TimeStamp] DESC, [Id] DESC)", schemaSql);
        Assert.Contains("ONLINE = ON", schemaSql);

        var backfillSql = SqlLogSourceContextBackfillService.BackfillBatchSql;
        Assert.Contains("TOP (@batchSize)", backfillSql);
        Assert.Contains("WHERE [Id] > @lastId AND [SourceContext] IS NULL", backfillSql);
        Assert.Contains("N''", backfillSql);
        Assert.Contains("OUTPUT inserted.[Id]", backfillSql);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
