using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;
using Mkx.Templates.Shared.DTOs.Logging;

namespace Mkx.Templates.Infrastructure.Logging;

/// <summary>
/// Builds sargable, single-scan T-SQL queries for <see cref="SqlSystemLogService"/>.
/// Reads the dedicated <c>[SourceContext]</c> column directly and evaluates the XML XQuery fallback
/// only when <c>[SourceContext] IS NULL</c> (historical rows pending background backfill).
/// </summary>
public static class SqlSystemLogQueryBuilder
{
    private const string LegacySourceXmlExpr =
        """TRY_CONVERT(xml, [Properties]).value('(/properties/property[@key="SourceContext"]/text())[1]', 'nvarchar(512)')""";

    private const string LegacySourceXmlExprAliased =
        """TRY_CONVERT(xml, l.[Properties]).value('(/properties/property[@key="SourceContext"]/text())[1]', 'nvarchar(512)')""";

    private const string SourceProjection = $"""
        CASE
            WHEN [SourceContext] IS NOT NULL THEN [SourceContext]
            ELSE {LegacySourceXmlExpr}
        END
        """;

    private const string SourceProjectionAliased = $"""
        CASE
            WHEN l.[SourceContext] IS NOT NULL THEN l.[SourceContext]
            ELSE {LegacySourceXmlExprAliased}
        END
        """;

    public sealed record BuiltQuery(string Sql, IReadOnlyList<SqlParameter> Parameters);

    public static BuiltQuery BuildGetAll(SystemLogFilter filter, DateTime? now = null)
    {
        var search = string.IsNullOrWhiteSpace(filter.Search) ? null : filter.Search.Trim();
        var hasFrom = filter.Hours > 0;
        var hasLevel = !string.IsNullOrEmpty(filter.Level);
        var hasSearch = search is not null;
        var searchId = 0;
        var hasSearchId = hasSearch && int.TryParse(search, out searchId);

        var parameters = new List<SqlParameter>(6);
        if (hasFrom)
        {
            // The default Serilog datetime column preserves the server's wall-clock time.
            var from = (now ?? DateTime.Now).AddHours(-filter.Hours);
            parameters.Add(new SqlParameter("@from", SqlDbType.DateTime) { Value = from });
        }

        if (hasLevel)
            parameters.Add(new SqlParameter("@level", SqlDbType.NVarChar, 128) { Value = filter.Level! });

        if (hasSearch)
        {
            parameters.Add(new SqlParameter("@searchPattern", SqlDbType.NVarChar, 410) { Value = BuildLikePattern(search!) });
            if (hasSearchId)
                parameters.Add(new SqlParameter("@searchId", SqlDbType.Int) { Value = searchId });
        }

        parameters.Add(new SqlParameter("@skip", SqlDbType.Int) { Value = filter.Skip });
        parameters.Add(new SqlParameter("@take", SqlDbType.Int) { Value = filter.Take });

        var sql = hasSearch
            ? BuildSearchSql(hasFrom, hasLevel, hasSearchId)
            : BuildBrowseSql(hasFrom, hasLevel);

        return new BuiltQuery(sql, parameters);
    }

    public static BuiltQuery BuildGetById(int id)
    {
        var sql = $"""
            SELECT [Id], [TimeStamp], [Level], [Message], {SourceProjection},
                [MessageTemplate], [Exception], CONVERT(nvarchar(max), [Properties])
            FROM [dbo].[Logs]
            WHERE [Id] = @id;
            """;

        return new BuiltQuery(sql, [new SqlParameter("@id", SqlDbType.Int) { Value = id }]);
    }

    public static string BuildLikePattern(string search)
    {
        var sb = new StringBuilder(search.Length + 8);
        sb.Append('%');
        foreach (var ch in search)
        {
            if (ch is '\\' or '%' or '_' or '[')
                sb.Append('\\');
            sb.Append(ch);
        }

        sb.Append('%');
        return sb.ToString();
    }

    private static string BuildBrowseSql(bool hasFrom, bool hasLevel)
    {
        var countWhere = hasFrom ? "\nWHERE [TimeStamp] >= @from" : string.Empty;

        var pageConditions = new List<string>(2);
        if (hasLevel)
            pageConditions.Add("[Level] = @level");
        if (hasFrom)
            pageConditions.Add("[TimeStamp] >= @from");

        var pageWhere = pageConditions.Count > 0
            ? "\n    WHERE " + string.Join(" AND ", pageConditions)
            : string.Empty;

        return $"""
            SELECT [Level], COUNT(*)
            FROM [dbo].[Logs]{countWhere}
            GROUP BY [Level];

            WITH PageIds AS (
                SELECT [Id], [TimeStamp]
                FROM [dbo].[Logs]{pageWhere}
                ORDER BY [TimeStamp] DESC, [Id] DESC
                OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY
            )
            SELECT l.[Id], l.[TimeStamp], l.[Level], LEFT(l.[Message], 700), {SourceProjectionAliased}
            FROM PageIds p
            INNER JOIN [dbo].[Logs] l ON l.[Id] = p.[Id]
            ORDER BY p.[TimeStamp] DESC, p.[Id] DESC;
            """;
    }

    private static string BuildSearchSql(bool hasFrom, bool hasLevel, bool hasSearchId)
    {
        var searchPredicates = new List<string>(5);
        if (hasSearchId)
            searchPredicates.Add("[Id] = @searchId");

        searchPredicates.Add("""[Message] LIKE @searchPattern ESCAPE N'\'""");
        searchPredicates.Add("""[Exception] LIKE @searchPattern ESCAPE N'\'""");
        searchPredicates.Add("""[SourceContext] LIKE @searchPattern ESCAPE N'\'""");
        searchPredicates.Add($"""([SourceContext] IS NULL AND [Properties] IS NOT NULL AND {LegacySourceXmlExpr} LIKE @searchPattern ESCAPE N'\')""");

        var searchClause = "(" + string.Join("\n    OR ", searchPredicates) + ")";
        var whereClause = hasFrom
            ? $"WHERE [TimeStamp] >= @from\n  AND {searchClause}"
            : $"WHERE {searchClause}";

        var levelWhere = hasLevel ? "\n    WHERE [Level] = @level" : string.Empty;

        return $"""
            CREATE TABLE #matches (
                [Id] INT NOT NULL,
                [TimeStamp] DATETIME NULL,
                [Level] NVARCHAR(128) NULL
            );

            INSERT INTO #matches ([Id], [TimeStamp], [Level])
            SELECT [Id], [TimeStamp], [Level]
            FROM [dbo].[Logs]
            {whereClause};

            SELECT [Level], COUNT(*)
            FROM #matches
            GROUP BY [Level];

            WITH PageIds AS (
                SELECT [Id], [TimeStamp]
                FROM #matches{levelWhere}
                ORDER BY [TimeStamp] DESC, [Id] DESC
                OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY
            )
            SELECT l.[Id], l.[TimeStamp], l.[Level], LEFT(l.[Message], 700), {SourceProjectionAliased}
            FROM PageIds p
            INNER JOIN [dbo].[Logs] l ON l.[Id] = p.[Id]
            ORDER BY p.[TimeStamp] DESC, p.[Id] DESC;

            DROP TABLE #matches;
            """;
    }
}
