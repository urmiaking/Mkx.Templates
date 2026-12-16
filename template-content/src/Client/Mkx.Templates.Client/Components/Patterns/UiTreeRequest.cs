namespace Mkx.Templates.Client.Components.Patterns;

public sealed record UiTreeOption(string Key, string Label, bool HasChildren = false, string? Detail = null);
public readonly record struct UiTreeRequest(string? ParentKey, string Query, int Limit);
