namespace Mkx.Templates.Client.Components.UI;

/// <summary>Stable value, display label and optional search aliases for a bounded choice list.</summary>
public sealed record UiOption<T>(T Value, string Label, string? SearchText = null, bool Disabled = false);
