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
    }
}