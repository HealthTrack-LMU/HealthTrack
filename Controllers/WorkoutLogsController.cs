using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

// Clients add, edit and delete their own workout logs (REQ-FUNC-5.5).
// The rules, queries and encryption live in LogService; this controller only picks the response.
[Authorize(Roles = AppRoles.Client)]
public class WorkoutLogsController(LogService logs) : Controller
{
    // List of my logs, filtered by date range, newest first, 10 per page (REQ-FUNC-5.8).
    [HttpGet]
    public async Task<IActionResult> Index(DateOnly? from, DateOnly? to, int page = 1)
    {
        var paged = await logs.ListWorkoutsAsync(from, to, page);
        ViewData["Page"] = paged.Page;       // the shared pager and filter partials read these
        ViewData["Pages"] = paged.Pages;
        ViewData["From"] = paged.From;
        ViewData["To"] = paged.To;
        ViewData["PlanItems"] = await logs.GetWorkoutPlanItemsAsync();
        return View(paged.Items);
    }

    // The optional workoutPlanItemId comes from a dashboard quick-log link; LogService prefills only for an offered item.
    [HttpGet]
    public async Task<IActionResult> Create(int? workoutPlanItemId)
    {
        ModelState.Clear();   // a bad query value must not show up in the form or as an error
        var offered = await logs.GetWorkoutPlanItemsAsync();
        ViewData["PlanItems"] = offered;
        return View("Form", await logs.PrefillWorkoutAsync(workoutPlanItemId, offered));
    }

    // Invalid form (for example duration 0) shows errors and saves nothing.
    [HttpPost]
    public async Task<IActionResult> Create(WorkoutLogViewModel model)
    {
        var offered = await logs.GetWorkoutPlanItemsAsync();
        ViewData["PlanItems"] = offered;
        if (logs.CheckWorkoutPlanItem(offered, model.WorkoutPlanItemId) is { } itemError)
            ModelState.AddModelError(nameof(model.WorkoutPlanItemId), itemError);
        if (!ModelState.IsValid) return View("Form", model);

        var result = await logs.CreateWorkoutAsync(model);
        if (!result.Succeeded) return ShowFormError(result, model);

        TempData["StatusMessage"] = "Workout logged.";
        return RedirectToAction(nameof(Index));
    }

    // A log that is not mine (or does not exist) is forbidden.
    [HttpGet]
    public async Task<IActionResult> Edit(int id, DateOnly? from, DateOnly? to, int page = 1)
    {
        KeepFilter(from, to, page);
        var model = await logs.GetWorkoutForEditAsync(id);
        if (model is null) return Forbid();

        ViewData["PlanItems"] = await logs.GetWorkoutPlanItemsAsync(id);
        return View("Form", model);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, WorkoutLogViewModel model, DateOnly? from, DateOnly? to, int page = 1)
    {
        KeepFilter(from, to, page);
        if (await logs.GetWorkoutForEditAsync(id) is null) return Forbid();

        model.Id = id;   // the form view decides Create or Edit from this
        var offered = await logs.GetWorkoutPlanItemsAsync(id);
        ViewData["PlanItems"] = offered;
        if (logs.CheckWorkoutPlanItem(offered, model.WorkoutPlanItemId) is { } itemError)
            ModelState.AddModelError(nameof(model.WorkoutPlanItemId), itemError);
        if (!ModelState.IsValid) return View("Form", model);

        var result = await logs.UpdateWorkoutAsync(id, model);
        if (!result.Succeeded) return ShowFormError(result, model);

        TempData["StatusMessage"] = "Workout updated.";
        return BackToList(from, to, page);
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id, DateOnly? from, DateOnly? to, int page = 1)
    {
        var result = await logs.DeleteWorkoutAsync(id);
        if (result.Outcome == ServiceOutcome.Forbidden) return Forbid();
        if (!result.Succeeded)
        {
            TempData["ErrorMessage"] = result.Message;
            return BackToList(from, to, page);
        }

        TempData["StatusMessage"] = "Workout deleted.";
        return BackToList(from, to, page);
    }

    // Remembers the list filter the user came from (dates and page numbers only, never a URL),
    // so the form and the redirect can take them back to the same list. Bad values count as "no filter".
    private void KeepFilter(DateOnly? from, DateOnly? to, int page)
    {
        ModelState.Remove(nameof(from));
        ModelState.Remove(nameof(to));
        ModelState.Remove(nameof(page));
        ViewData["From"] = from;
        ViewData["To"] = to;
        ViewData["Page"] = page;
    }

    // Back to the list with the same filter and page.
    private RedirectToActionResult BackToList(DateOnly? from, DateOnly? to, int page) =>
        RedirectToAction(nameof(Index), new
        {
            from = from?.ToString("yyyy-MM-dd"),
            to = to?.ToString("yyyy-MM-dd"),
            page = page > 1 ? page : (int?)null
        });

    // Maps a failed save to the response: Forbid, or the form again with the message and the user's input.
    private IActionResult ShowFormError(ServiceResult result, WorkoutLogViewModel model)
    {
        if (result.Outcome == ServiceOutcome.Forbidden) return Forbid();
        ModelState.AddModelError(result.Field ?? string.Empty, result.Message!);
        return View("Form", model);
    }
}
