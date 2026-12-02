namespace Mkx.Templates.Shared.DTOs.Users;

// Role and direct claims are optional, independent filters applied before pagination.
public sealed record UserBrowse(string? Role = null, bool? HasDirectClaims = null);
