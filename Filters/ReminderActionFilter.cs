using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Filters;
using HealthTrack.Services;
using Microsoft.AspNetCore.Identity;
using HealthTrack.Models;

namespace HealthTrack.Filters
{
    public class ReminderActionFilter : IAsyncActionFilter
    {
        private readonly NotificationService _notificationService;
        private readonly UserManager<ApplicationUser> _userManager;

        public ReminderActionFilter(NotificationService notificationService, UserManager<ApplicationUser> userManager)
        {
            _notificationService = notificationService;
            _userManager = userManager;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (context.HttpContext.User.Identity?.IsAuthenticated == true)
            {
                var user = await _userManager.GetUserAsync(context.HttpContext.User);
                if (user != null)
                {
                    await _notificationService.GenerateDueRemindersAsync(user.Id, DateTime.UtcNow);
                }
            }

            await next();
        }
    }
}