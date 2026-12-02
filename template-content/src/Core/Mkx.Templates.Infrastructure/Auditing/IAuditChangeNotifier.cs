namespace Mkx.Templates.Infrastructure.Auditing;

public interface IAuditChangeNotifier
{
    void NotifyCommitted();
}
