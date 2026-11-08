using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers
{
    // The signed-in user's notifications (REQ-FUNC-8.4). The user id always comes from the sign-in, never from the request.
    [Authorize]
    public class NotificationsController(NotificationService notifications, IAccessScopeService scope) : Controller
    {
        // One page of the list, newest first, 10 per page. Bad page numbers become the nearest valid page.
        [HttpGet]
        public async Task<IActionResult> Index(int page = 1)
        {
            if (scope.UserId is not { } userId) return Challenge();

            var result = await notifications.GetPageAsync(userId, page);
            return View(new NotificationListViewModel(result.Items, result.Page, result.Pages, result.UnreadCount));
        }

        // Marks one of the user's own notifications as read. Someone else's id changes nothing and shows no hint.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkRead(int id, int page = 1)
        {
            if (scope.UserId is not { } userId) return Challenge();

            await notifications.MarkReadAsync(id, userId);
            TempData["StatusMessage"] = "Notification marked as read.";
            return RedirectToAction(nameof(Index), new { page });
        }

        // Marks all of the user's own notifications as read.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkAllRead(int page = 1)
        {
            if (scope.UserId is not { } userId) return Challenge();

            await notifications.MarkAllReadAsync(userId);
            TempData["StatusMessage"] = "All notifications marked as read.";
            return RedirectToAction(nameof(Index), new { page });
        }
    }
}
