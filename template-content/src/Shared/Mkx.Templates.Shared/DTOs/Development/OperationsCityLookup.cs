namespace Mkx.Templates.Shared.DTOs.Development;

// The Development-only showcase owns this contract. Production catalogs use their own equivalent.
public sealed record OperationsCityOption(string Key, string Name, string Province, string County);
public sealed record OperationsCityPage(OperationsCityOption[] Items, int Total);
