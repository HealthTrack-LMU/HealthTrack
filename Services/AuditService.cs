using HealthTrack.Data;
using HealthTrack.Models;

namespace HealthTrack.Services;

/// <summary>Stores audit rows in the AuditLogs table; text is cut to the column lengths so logging cannot fail on size.</summary>
public class AuditService(ApplicationDbContext context) : IAuditService
{
    private const int ActionMaxLength = 100;
    private const int DetailMaxLength = 300;

    /// <inheritdoc />
    public async Task LogAsync(string? userId, string action, string? detail = null)
    {
        context.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = action.Length > ActionMaxLength ? action[..ActionMaxLength] : action,
            Detail = detail is { Length: > DetailMaxLength } ? detail[..DetailMaxLength] : detail,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
    }
}
