using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

/// <summary>Stores audit rows in the AuditLogs table; text is cut to the column lengths so logging cannot fail on size.</summary>
public class AuditService(ApplicationDbContext context, TimeProvider time) : IAuditService
{
    private const int ActionMaxLength = 100;
    private const int DetailMaxLength = 300;
    private const int LatestMaxCount = 100;

    /// <inheritdoc />
    public async Task LogAsync(string? userId, string action, string? detail = null)
    {
        context.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = action.Length > ActionMaxLength ? action[..ActionMaxLength] : action,
            Detail = detail is { Length: > DetailMaxLength } ? detail[..DetailMaxLength] : detail,
            CreatedAt = time.GetUtcNow().UtcDateTime
        });
        await context.SaveChangesAsync();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AuditEntryDto>> GetLatestAsync(int count = 50)
    {
        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "At least one entry must be requested.");
        }

        // Ordering and Take run in SQL; only the four displayed columns are read, never Detail. A row without a user has no actor.
        return await context.AuditLogs.AsNoTracking()
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Take(Math.Min(count, LatestMaxCount))
            .Select(a => new AuditEntryDto(a.User != null ? a.User.FullName : null, a.User != null ? a.User.Email : null, a.Action, a.CreatedAt))
            .ToListAsync();
    }

    /// <inheritdoc />
    public async Task Record(string trainerId, string clientId)
    {
        if (string.IsNullOrWhiteSpace(trainerId))
        {
            throw new ArgumentException("A trainer id is required.", nameof(trainerId));
        }

        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new ArgumentException("A client id is required.", nameof(clientId));
        }

        // No try/catch on purpose: a failed audit write must stop the request (fail closed).
        await LogAsync(trainerId, "TrainerViewedClient", clientId);
    }
}
