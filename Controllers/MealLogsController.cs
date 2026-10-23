using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Controllers;

// Clients add, edit and delete their own meal logs (REQ-FUNC-5.7).
[Authorize(Roles = AppRoles.Client)]
public class MealLogsController(
    ApplicationDbContext context,
    IAccessScopeService scope) : Controller
{
    // Only the logged in client's logs. Every action starts from this query.
    private IQueryable<MealLog> Mine =>
        scope.ScopeToCurrentUser(context.MealLogs, l => l.ClientId);

    // List of my meal logs, filtered by date range, newest first, 10 per page (REQ-FUNC-5.8).
    [HttpGet]
    public async Task<IActionResult> Index(DateOnly? from, DateOnly? to, int page = 1)
    {
        var query = Mine.AsNoTracking();
        if (from is not null) query = query.Where(l => l.LogDate >= from.Value);
        if (to is not null) query = query.Where(l => l.LogDate <= to.Value);

        var logs = await LogPaging.PageAsync(
            query.OrderByDescending(l => l.LogDate).ThenByDescending(l => l.Id),
            ViewData, page, from, to);
        await LoadPlanItemsAsync();
        return View(logs);
    }

    [HttpGet]
    public async Task<IActionResult> Create()
    {
        await LoadPlanItemsAsync();
        return View("Form", new MealLogViewModel());
    }

    // Invalid form (for example 6000 calories) shows errors and saves nothing.
    [HttpPost]
    public async Task<IActionResult> Create(MealLogViewModel model)
    {
        await LoadPlanItemsAsync();
        CheckPlanItem(model);
        if (!ModelState.IsValid) return View("Form", model);

        // Only logged in clients reach here, so UserId is never null
        var log = new MealLog { ClientId = scope.UserId! };
        Apply(log, model);   // copy the form values onto the entity
        context.MealLogs.Add(log);
        await context.SaveChangesAsync();

        TempData["Success"] = "Meal logged.";
        return RedirectToAction(nameof(Index));
    }

    // A log that is not mine (or does not exist) is forbidden.
    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var log = await Mine.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return Forbid();

        await LoadPlanItemsAsync(log.DietPlanItemId);
        return View("Form", new MealLogViewModel
        {
            Id = log.Id,
            LogDate = log.LogDate,
            MealType = log.MealType,
            Description = log.Description,
            Calories = log.Calories,
            DietPlanItemId = log.DietPlanItemId
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, MealLogViewModel model)
    {
        var log = await Mine.FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return Forbid();

        model.Id = id;
        await LoadPlanItemsAsync(log.DietPlanItemId);
        CheckPlanItem(model);
        if (!ModelState.IsValid) return View("Form", model);

        Apply(log, model);
        await context.SaveChangesAsync();

        TempData["Success"] = "Meal updated.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id)
    {
        var log = await Mine.FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return Forbid();

        context.MealLogs.Remove(log);
        await context.SaveChangesAsync();

        TempData["Success"] = "Meal deleted.";
        return RedirectToAction(nameof(Index));
    }

    // Diet plan items for the link dropdown (REQ-FUNC-5.9). keepId keeps an edited log's current link listed.
    private async Task LoadPlanItemsAsync(int? keepId = null) =>
        ViewData["PlanItems"] = await PlanLinks.MealItemsAsync(
            context, scope.UserId!, DateOnly.FromDateTime(DateTime.Today), keepId);

    // The chosen item must be one of the offered ones, so a client cannot link to someone else's plan.
    private void CheckPlanItem(MealLogViewModel model)
    {
        var offered = (List<SelectListItem>)ViewData["PlanItems"]!;
        if (!PlanLinks.IsOffered(offered, model.DietPlanItemId))
            ModelState.AddModelError(nameof(model.DietPlanItemId), "Choose one of your active diet plan items.");
    }

    // Copies form values onto the entity.
    private static void Apply(MealLog log, MealLogViewModel model)
    {
        log.LogDate = model.LogDate!.Value;
        log.MealType = model.MealType;
        log.Description = model.Description.Trim();
        log.Calories = model.Calories!.Value;
        log.DietPlanItemId = model.DietPlanItemId;
    }
}