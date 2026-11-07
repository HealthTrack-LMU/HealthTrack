using System.Security.Claims;
using HealthTrack.Services;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.ViewComponents
{
    // The one notification bell in the topbar: a link to /Notifications with the unread count (REQ-FUNC-8.4).
    // A failure here is logged and the bell renders without a badge, so it never breaks a page.
    public class NotificationBellViewComponent(
        NotificationService notificationService,
        ILogger<NotificationBellViewComponent> logger) : ViewComponent
    {
        public async Task<IViewComponentResult> InvokeAsync()
        {
            var userId = UserClaimsPrincipal.FindFirstValue(ClaimTypes.NameIdentifier);
            var unread = 0;

            if (!string.IsNullOrEmpty(userId))
            {
                try
                {
                    unread = await notificationService.UnreadCountAsync(userId);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Could not count unread notifications for user {UserId}.", userId);
                }
            }

            return View(unread);
        }
    }
}
