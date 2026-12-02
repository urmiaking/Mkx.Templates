using Mkx.Templates.Shared.DTOs.Logging;

namespace Mkx.Templates.Shared.Abstractions;

public interface ISystemLogService
{
    Task<SystemLogPage> GetAllAsync(SystemLogFilter filter, CancellationToken cancellationToken);
    Task<SystemLogDetail?> GetAsync(int id, CancellationToken cancellationToken);
}
