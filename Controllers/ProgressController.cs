using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using HealthTrack.Models;
using HealthTrack.Services;

namespace HealthTrack.Controllers
{
    [Authorize(Roles = "Client")]
    public class ProgressController : Controller
    {
        private readonly ProgressService _progressService;
        private readonly UserManager<ApplicationUser> _userManager;

        public ProgressController(ProgressService progressService, UserManager<ApplicationUser> userManager)
        {
            _progressService = progressService;
            _userManager = userManager;
        }

        [HttpGet]
        public IActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public async Task<JsonResult> WeightData(int days = 30)
        {
            string? userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId))
            {
                return Json(new { labels = new string[0], weights = new decimal[0], bmis = new decimal[0] });
            }

            var trend = await _progressService.GetWeightTrendAsync(userId, days);

            var data = new
            {
                labels = trend.Select(t => t.Date).ToArray(),
                weights = trend.Select(t => t.Weight).ToArray(),
                bmis = trend.Select(t => t.Bmi).ToArray()
            };

            return Json(data);
        }

        [HttpGet]
        public async Task<JsonResult> WeeklyCaloriesData()
        {
            string? userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Json(new { labels = new string[0], data = new int[0] });

            var weekly = await _progressService.GetWeeklyCaloriesAsync(userId);

            return Json(new
            {
                labels = weekly.Select(w => w.WeekLabel).ToArray(),
                data = weekly.Select(w => w.TotalCaloriesBurned).ToArray()
            });
        }

        [HttpGet]
        public async Task<JsonResult> DailyCaloriesData()
        {
            string? userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Json(new { labels = new string[0], consumed = new int[0], target = new int[0] });

            var daily = await _progressService.GetDailyCalorieComparisonAsync(userId);

            return Json(new
            {
                labels = daily.Select(d => d.Date).ToArray(),
                consumed = daily.Select(d => d.CaloriesConsumed).ToArray(),
                target = daily.Select(d => d.CalorieTarget).ToArray()
            });
        }
    }
}