namespace Mkx.Templates.Infrastructure.Auditing;

public sealed class AuditTrailOptions
{
    public bool Enabled { get; set; } = true;
    public bool CaptureIpAddress { get; set; }
}
