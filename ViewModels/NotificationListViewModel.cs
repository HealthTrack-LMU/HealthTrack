using HealthTrack.Models;

namespace HealthTrack.ViewModels;

// One line on the Notifications page: only what the page shows, never the entity.
public sealed record NotificationRow(int Id, NotificationType Type, string Message, bool IsRead, DateTime CreatedAt);

// One page of the Notifications list (REQ-FUNC-8.4).
public sealed record NotificationListViewModel(IReadOnlyList<NotificationRow> Items, int Page, int Pages, int UnreadCount);
