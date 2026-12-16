namespace Mkx.Templates.Client.Components.Patterns;

public sealed record UiTimelineEvent(string Title, DateTimeOffset? When = null, string? Summary = null);
