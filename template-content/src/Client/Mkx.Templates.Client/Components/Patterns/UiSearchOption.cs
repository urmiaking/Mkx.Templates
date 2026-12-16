namespace Mkx.Templates.Client.Components.Patterns;

public sealed record UiSearchOption<T>(T Value, string Label, string? Detail = null);
public readonly record struct UiSearchRequest(string Query, int Limit);
