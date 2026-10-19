using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using HealthTrack.Models;
using HealthTrack.Services;

namespace HealthTrack.Controllers
{
    [Authorize(Roles = "Trainer,Administrator")]
    public class ReportsController : Controller
    {
        private readonly ReportService _reportService;
        private readonly UserManager<ApplicationUser> _userManager;

        public ReportsController(ReportService reportService, UserManager<ApplicationUser> userManager)
        {
            _reportService = reportService;
            _userManager = userManager;
        }

        [HttpGet]
        public async Task<IActionResult> Index(string? startDate, string? endDate, string tab = "performance")
        {
            string? userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Challenge();

            bool isAdmin = User.IsInRole("Administrator");
            ViewBag.IsAdmin = isAdmin;
            ViewBag.ActiveTab = tab;

            if (tab == "routines")
            {
                var routines = await _reportService.GetPopularRoutinesAsync(userId, isAdmin);
                return View("Routines", routines);
            }
            else if (tab == "engagement" && isAdmin)
            {
                var stats = await _reportService.GetEngagementStatsAsync();
                return View("Engagement", stats);
            }

            DateOnly start = string.IsNullOrEmpty(startDate) ? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)) : DateOnly.Parse(startDate);
            DateOnly end = string.IsNullOrEmpty(endDate) ? DateOnly.FromDateTime(DateTime.UtcNow) : DateOnly.Parse(endDate);

            ViewBag.StartDate = start.ToString("yyyy-MM-dd");
            ViewBag.EndDate = end.ToString("yyyy-MM-dd");

            var performanceData = await _reportService.GetClientPerformanceReportAsync(userId, start, end);
            return View("Index", performanceData);
        }

        [HttpGet]
        public async Task<IActionResult> ExportCsv(string? startDate, string? endDate)
        {
            string? userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Challenge();

            DateOnly start = string.IsNullOrEmpty(startDate) ? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)) : DateOnly.Parse(startDate);
            DateOnly end = string.IsNullOrEmpty(endDate) ? DateOnly.FromDateTime(DateTime.UtcNow) : DateOnly.Parse(endDate);

            var performanceData = await _reportService.GetClientPerformanceReportAsync(userId, start, end);
            var csvBytes = ReportService.GenerateClientPerformanceCsv(performanceData);

            return File(csvBytes, "text/csv", $"ClientPerformance_{start:yyyyMMdd}_{end:yyyyMMdd}.csv");
        }
    }
}