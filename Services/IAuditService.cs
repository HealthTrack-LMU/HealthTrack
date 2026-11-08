namespace HealthTrack.Services;

/// <summary>One audit row for the Administrator's activity panel: actor, action and UTC time. No detail text and no ids (REQ-FUNC-4.6).</summary>
public sealed record AuditEntryDto(string? ActorName, string? ActorEmail, string Action, DateTime CreatedAt);

/// <summary>Writes audit rows for logins, account and role changes and trainer access (REQ-NF-SEC audit logging).</summary>
public interface IAuditService
{
    /// <summary>Records one action. The detail must never contain passwords or other secrets.</summary>
    Task LogAsync(string? userId, string action, string? detail = null);

    /// <summary>
    /// Records one Trainer view of a Client's data (REQ-NF-SEC-3.10): UserId = trainer, Action = TrainerViewedClient,
    /// Detail = client id. Every view is its own row. Throws ArgumentException for a blank id and lets database
    /// failures propagate, so callers never return client data without an audit trail.
    /// </summary>
    /// <remarks>
    /// This saves the whole scoped context, so it also commits any changes the caller already staged. Call it BEFORE
    /// staging other changes in the same unit of work, or inside a transaction the caller owns.
    /// </remarks>
    Task Record(string trainerId, string clientId);

    /// <summary>
    /// The newest audit rows, newest first (CreatedAt, then Id, descending). Count must be at least 1 and is capped at 100.
    /// A row with no user has no actor. Read-only.
    /// </summary>
    Task<IReadOnlyList<AuditEntryDto>> GetLatestAsync(int count = 50);
}
