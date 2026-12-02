using Mkx.Templates.Sdk.Server.Shared.Data;
using Mkx.Templates.Shared.DTOs.Auditing;

namespace Mkx.Templates.Shared.Abstractions;

public interface IAuditTrailService
{
    Task<PagedList<AuditSummary>> GetAllAsync(AuditFilter filter, CancellationToken cancellationToken = default);
    Task<AuditWindow> GetWindowAsync(AuditFilter filter, CancellationToken cancellationToken = default);
    Task<AuditDetail> GetAsync(Guid id, CancellationToken cancellationToken = default);
}
