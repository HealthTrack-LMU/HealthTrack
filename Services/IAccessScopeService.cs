using System.Linq.Expressions;

namespace HealthTrack.Services;

/// <summary>
/// Counts an Administrator may see (BR-08). Integers only, so no row-level health data can travel through it.
/// </summary>
public sealed record AggregateCounts(
    int Clients, int Trainers, int Administrators, int AssignedClients,
    int WorkoutLogs, int MealLogs, int HealthMeasurements, int Appointments);

/// <summary>
/// The single place that decides who may see which personal data (BR-02, BR-03, BR-08, REQ-NF-SEC-3.5).
/// The current user always comes from the authenticated principal, never from request data.
/// </summary>
public interface IAccessScopeService
{
    /// <summary>Id of the signed-in user, or null for an anonymous request.</summary>
    string? UserId { get; }

    bool IsClient { get; }
    bool IsTrainer { get; }
    bool IsAdministrator { get; }

    /// <summary>
    /// True when the current user is that Client, or a Trainer the Client is currently assigned to.
    /// False for Administrators, everyone else and ids that do not exist (so ids cannot be probed).
    /// </summary>
    Task<bool> CanAccessClientAsync(string? clientId, CancellationToken cancellationToken = default);

    /// <summary>True when the Client is currently assigned to that Trainer (Users.TrainerId); blank or unknown ids give false.</summary>
    Task<bool> IsAssignedAsync(string? trainerId, string? clientId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Restricts a query to rows the current user may see, inside the SQL: a Client gets own rows, a Trainer the rows of
    /// currently assigned Clients, everyone else (Administrators included) nothing. A row that is missing and a row that
    /// is forbidden are indistinguishable, so callers treat both as Access Denied.
    /// </summary>
    /// <param name="query">The entity set to restrict.</param>
    /// <param name="ownerId">The column holding the owning Client's user id, e.g. <c>l =&gt; l.ClientId</c>.</param>
    IQueryable<T> ScopeToCurrentUser<T>(IQueryable<T> query, Expression<Func<T, string>> ownerId);

    /// <summary>System-wide counts for an Administrator; null for any other user.</summary>
    Task<AggregateCounts?> GetAggregateCountsAsync(CancellationToken cancellationToken = default);
}
