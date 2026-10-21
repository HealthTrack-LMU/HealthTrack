using HealthTrack.Data;
using HealthTrack.Models;

namespace HealthTrack.Services;

/// <summary>
/// Adds an in-app alert row (Notification, Type = Alert) to the context; the caller saves. Kept tiny on purpose:
/// Component 8 owns the full notification service and can replace the calls to this helper later.
/// </summary>
public static class AlertQueue
{
    private const int MessageMaxLength = 300;

    public static void Add(ApplicationDbContext context, string userId, string message, string? relatedType = null, int? relatedId = null)
    {
        context.Notifications.Add(new Notification
        {
            UserId = userId,
            Type = NotificationType.Alert,
            Message = message.Length > MessageMaxLength ? message[..MessageMaxLength] : message,
            RelatedType = relatedType,
            RelatedId = relatedId,
            CreatedAt = DateTime.UtcNow
        });
    }
}