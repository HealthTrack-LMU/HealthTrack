namespace HealthTrack.Services;

/// <summary>Writes audit rows for logins, account and role changes and trainer access (REQ-NF-SEC audit logging).</summary>
public interface IAuditService
{
    /// <summary>Records one action. The detail must never contain passwords or other secrets.</summary>
    Task LogAsync(string? userId, string action, string? detail = null);
}
