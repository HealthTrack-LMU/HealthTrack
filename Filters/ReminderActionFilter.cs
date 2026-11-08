using System.Security.Claims;
using HealthTrack.Services;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HealthTrack.Filters
{
    // Generates due reminders once per page load (GET) for a signed-in user (REQ-FUNC-8.1, SRS 3.8).
    // A reminder failure is logged and never breaks the page.
    public class ReminderActionFilter(
        NotificationService notificationService,
        TimeProvider timeProvider,
        ILogger<ReminderActionFilter> logger) : IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var user = context.HttpContext.User;
            var userId = user.Identity?.IsAuthenticated == true ? user.FindFirstValue(ClaimTypes.NameIdentifier) : null;

            // Only page loads (GET) make reminders: a POST must not create them under the setting it is about to change.
            if (HttpMethods.IsGet(context.HttpContext.Request.Method) && !string.IsNullOrEmpty(userId))
            {
                try
                {
                    await notificationService.GenerateDueRemindersAsync(userId, timeProvider.GetUtcNow().UtcDateTime);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Reminder generation failed for user {UserId}.", userId);
                }
            }

            await next();
        }
    }
}
