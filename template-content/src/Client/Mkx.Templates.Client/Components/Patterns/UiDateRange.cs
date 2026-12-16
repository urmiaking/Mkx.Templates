namespace Mkx.Templates.Client.Components.Patterns;

public readonly record struct UiDateRange(DateOnly? Start, DateOnly? End)
{
    public bool IsEmpty => Start is null && End is null;
    public bool IsComplete => Start.HasValue && End.HasValue;
    public bool IsOrdered => Start is null || End is null || Start <= End;
    public bool IsWithin(DateOnly? min, DateOnly? max)
        => IsOrdered && InRange(Start, min, max) && InRange(End, min, max);

    private static bool InRange(DateOnly? value, DateOnly? min, DateOnly? max)
        => value is null || (min is null || value >= min) && (max is null || value <= max);
}
