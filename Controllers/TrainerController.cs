using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>
/// Trainer-only pages about one assigned Client (REQ-FUNC-3.2, 3.3, BR-03): the read-only detail page and its chart feeds.
/// Administrators have no access (BR-08). Ownership is checked first through IAccessScopeService on every route, and a Client
/// who is missing, not a Client or not assigned gets the same 403. The controller holds no queries.
/// </summary>
[Authorize(Roles = AppRoles.Trainer)]
[Route("Trainer")]
public class TrainerController(IAccessScopeService scope, TrainerClientService clients, ProgressService progress) : Controller
{
    private static readonly int[] TrendRanges = [30, 90, 365];

    /// <summary>
    /// The client detail page. Each page load is audited by the service before any data is read (REQ-NF-SEC-3.10); if that
    /// write fails the page is not shown. A rejected feedback form comes back through TempData (Post-Redirect-Get), so a
    /// validation error never re-renders client data inside the POST.
    /// </summary>
    [HttpGet("Client/{id}")]
    public async Task<IActionResult> Client(string id, int workoutPage = 1, int mealPage = 1, int measurementPage = 1)
    {
        // The service checks ownership first, before it writes the audit row or reads any data, so it is the only guard here.
        var result = await clients.GetDetailAsync(id, workoutPage, mealPage, measurementPage);
        switch (result.Outcome)
        {
            case TrainerClientOutcome.Forbidden:
                return Forbid();
            case TrainerClientOutcome.AuditFailed:
                TempData["ErrorMessage"] = "The client page could not be opened right now. Please try again.";
                return Redirect(DashboardRoutes.Trainer);
            default:
                return View(result.Detail! with
                {
                    Draft = TempData["FeedbackDraft"] as string,
                    FeedbackError = TempData["FeedbackError"] as string
                });
        }
    }

    // Weight and BMI points for 30, 90 or 365 days, oldest first (the same feed the Client's progress page reads).
    [HttpGet("Client/{id}/WeightData")]
    public async Task<IActionResult> WeightData(string id, int days = 30)
    {
        if (!await scope.CanAccessClientAsync(id))
        {
            return Forbid();
        }

        if (!ModelState.IsValid || !TrendRanges.Contains(days))
        {
            return Bad("The range must be 30, 90 or 365 days.");
        }

        var trend = await progress.GetWeightTrendAsync(id, days);
        return Json(new
        {
            labels = trend.Select(t => t.Date),
            weights = trend.Select(t => t.Weight),
            bmis = trend.Select(t => t.Bmi),
            categories = trend.Select(t => t.Category)
        });
    }

    [HttpGet("Client/{id}/WeeklyCaloriesData")]
    public async Task<IActionResult> WeeklyCaloriesData(string id, int weeks = 8)
    {
        if (!await scope.CanAccessClientAsync(id))
        {
            return Forbid();
        }

        if (!ModelState.IsValid || weeks is < 1 or > 52)
        {
            return Bad("The number of weeks must be between 1 and 52.");
        }

        var data = await progress.GetWeeklyCaloriesAsync(id, weeks);
        return Json(new { labels = data.Select(w => w.WeekLabel), data = data.Select(w => w.TotalCaloriesBurned) });
    }

    [HttpGet("Client/{id}/DailyCaloriesData")]
    public async Task<IActionResult> DailyCaloriesData(string id, int days = 14)
    {
        if (!await scope.CanAccessClientAsync(id))
        {
            return Forbid();
        }

        if (!ModelState.IsValid || days is < 1 or > 90)
        {
            return Bad("The number of days must be between 1 and 90.");
        }

        var data = await progress.GetDailyCalorieComparisonAsync(id, days);
        return Json(new
        {
            labels = data.Select(d => d.Date),
            consumed = data.Select(d => d.CaloriesConsumed),
            target = data.Select(d => d.CalorieTarget)
        });
    }

    private BadRequestObjectResult Bad(string message) => BadRequest(new { error = message });
}
