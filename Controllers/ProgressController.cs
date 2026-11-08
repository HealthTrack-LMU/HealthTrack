using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>
/// The signed-in Client's progress page and the JSON feeds for its charts (REQ-FUNC-7.1 to 7.4, BR-02).
/// The user id comes from the principal only; no request value can select another Client.
/// </summary>
[Authorize(Roles = AppRoles.Client)]
public class ProgressController(ProgressService progress, IAccessScopeService scope) : Controller
{
    private static readonly int[] TrendRanges = [30, 90, 365];

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        if (scope.UserId is not { } userId)
        {
            return Forbid();
        }

        return View(new ProgressViewModel { Current = await progress.GetCurrentBmiAsync(userId) });
    }

    // Weight and BMI points for 30, 90 or 365 days, oldest first.
    [HttpGet]
    public async Task<IActionResult> WeightData(int days = 30)
    {
        if (scope.UserId is not { } userId)
        {
            return Forbid();
        }

        if (!ModelState.IsValid || !TrendRanges.Contains(days))
        {
            return Bad("The range must be 30, 90 or 365 days.");
        }

        try
        {
            var trend = await progress.GetWeightTrendAsync(userId, days);
            return Json(new
            {
                labels = trend.Select(t => t.Date),
                weights = trend.Select(t => t.Weight),
                bmis = trend.Select(t => t.Bmi),
                categories = trend.Select(t => t.Category)
            });
        }
        catch (ArgumentOutOfRangeException)
        {
            return Bad("The range must be 30, 90 or 365 days.");
        }
    }

    [HttpGet]
    public async Task<IActionResult> WeeklyCaloriesData(int weeks = 8)
    {
        if (scope.UserId is not { } userId)
        {
            return Forbid();
        }

        if (!ModelState.IsValid || weeks is < 1 or > 52)
        {
            return Bad("The number of weeks must be between 1 and 52.");
        }

        var data = await progress.GetWeeklyCaloriesAsync(userId, weeks);
        return Json(new { labels = data.Select(w => w.WeekLabel), data = data.Select(w => w.TotalCaloriesBurned) });
    }

    [HttpGet]
    public async Task<IActionResult> DailyCaloriesData(int days = 14)
    {
        if (scope.UserId is not { } userId)
        {
            return Forbid();
        }

        if (!ModelState.IsValid || days is < 1 or > 90)
        {
            return Bad("The number of days must be between 1 and 90.");
        }

        var data = await progress.GetDailyCalorieComparisonAsync(userId, days);
        return Json(new
        {
            labels = data.Select(d => d.Date),
            consumed = data.Select(d => d.CaloriesConsumed),
            target = data.Select(d => d.CalorieTarget)
        });
    }

    private BadRequestObjectResult Bad(string message) => BadRequest(new { error = message });
}
