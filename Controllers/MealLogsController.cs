using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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

    // List of my meal logs, newest first.
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var logs = await Mine.AsNoTracking()
            .OrderByDescending(l => l.LogDate)
            .ThenByDescending(l => l.Id)
            .ToListAsync();
        return View(logs);
    }

    [HttpGet]
    public IActionResult Create() => View("Form", new MealLogViewModel());

    // Invalid form (for example 6000 calories) shows errors and saves nothing.
    [HttpPost]
    public async Task<IActionResult> Create(MealLogViewModel model)
    {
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

        return View("Form", new MealLogViewModel
        {
            Id = log.Id,
            LogDate = log.LogDate,
            MealType = log.MealType,
            Description = log.Description,
            Calories = log.Calories
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, MealLogViewModel model)
    {
        var log = await Mine.FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return Forbid();

        model.Id = id;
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

    // Copies form values onto the entity.
    private static void Apply(MealLog log, MealLogViewModel model)
    {
        log.LogDate = model.LogDate!.Value;
        log.MealType = model.MealType;
        log.Description = model.Description.Trim();
        log.Calories = model.Calories!.Value;
    }
}