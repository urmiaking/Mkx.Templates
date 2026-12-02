using System.ComponentModel.DataAnnotations;

namespace Mkx.Templates.Shared.DTOs.Logging;

public sealed record SystemLogFilter(
    [Range(0, int.MaxValue - 100)] int Skip = 0,
    [Range(1, 100)] int Take = 25,
    [StringLength(200)] string? Search = null,
    [RegularExpression("Verbose|Debug|Information|Warning|Error|Fatal")] string? Level = null,
    [Range(0, 720)] int Hours = 24);

public sealed record SystemLogSummary(int Id, DateTime? Timestamp, string? Level, string Message, string? Source);
public sealed record SystemLogLevelCount(string? Level, int Count);
public sealed record SystemLogPage(bool Enabled, IReadOnlyList<SystemLogSummary> Entries, IReadOnlyList<SystemLogLevelCount> Levels);
public sealed record SystemLogDetail(SystemLogSummary Event, string? MessageTemplate, string? Exception, string? Properties);
