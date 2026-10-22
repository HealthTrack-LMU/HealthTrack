using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Controllers;

// Clients add, edit and delete their own workout logs (REQ-FUNC-5.5).
[Authorize(Roles = AppRoles.Client)]
public class WorkoutLogsController(
    ApplicationDbContext context,
    IAccessScopeService scope,
    IEncryptionService encryption) : Controller
{
    // Only the logged in client's logs. Every action starts from this query.
    private IQueryable<WorkoutLog> Mine =>
        scope.ScopeToCurrentUser(context.WorkoutLogs, l => l.ClientId);

    // List of my logs, filtered by date range, newest first, 10 per page (REQ-FUNC-5.8).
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
        return View("Form", new WorkoutLogViewModel());
    }

    // Invalid form (for example duration 0) shows errors and saves nothing.
    [HttpPost]
    public async Task<IActionResult> Create(WorkoutLogViewModel model)
    {
        await LoadPlanItemsAsync();
        CheckPlanItem(model);
        if (!ModelState.IsValid) return View("Form", model);

        // Only logged in clients reach here, so UserId is never null
        var log = new WorkoutLog { ClientId = scope.UserId! };
        Apply(log, model);   // copy the form values and encrypt the notes
        context.WorkoutLogs.Add(log);
        await context.SaveChangesAsync();

        TempData["Success"] = "Workout logged.";
        return RedirectToAction(nameof(Index));
    }

    // A log that is not mine (or does not exist) is forbidden.
    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var log = await Mine.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return Forbid();

        await LoadPlanItemsAsync(log.WorkoutPlanItemId);
        return View("Form", new WorkoutLogViewModel
        {
            Id = log.Id,
            LogDate = log.LogDate,
            ExerciseName = log.ExerciseName,
            DurationMinutes = log.DurationMinutes,
            CaloriesBurned = log.CaloriesBurned,
            WorkoutPlanItemId = log.WorkoutPlanItemId,
            Notes = encryption.Decrypt(log.NotesEnc)   // show notes as plain text
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, WorkoutLogViewModel model)
    {
        var log = await Mine.FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return Forbid();

        await LoadPlanItemsAsync(log.WorkoutPlanItemId);
        CheckPlanItem(model);
        if (!ModelState.IsValid) return View("Form", model);

        Apply(log, model);
        await context.SaveChangesAsync();

        TempData["Success"] = "Workout updated.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id)
    {
        var log = await Mine.FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return Forbid();

        context.WorkoutLogs.Remove(log);
        await context.SaveChangesAsync();

        TempData["Success"] = "Workout deleted.";
        return RedirectToAction(nameof(Index));
    }

    // Today's plan items for the link dropdown (REQ-FUNC-5.9). keepId keeps an edited log's current link listed.
    private async Task LoadPlanItemsAsync(int? keepId = null) =>
        ViewData["PlanItems"] = await PlanLinks.WorkoutItemsAsync(
            context, scope.UserId!, DateOnly.FromDateTime(DateTime.Today), keepId);

    // The chosen item must be one of the offered ones, so a client cannot link to someone else's plan.
    private void CheckPlanItem(WorkoutLogViewModel model)
    {
        var offered = (List<SelectListItem>)ViewData["PlanItems"]!;
        if (!PlanLinks.IsOffered(offered, model.WorkoutPlanItemId))
            ModelState.AddModelError(nameof(model.WorkoutPlanItemId), "Choose one of today's plan items.");
    }

    // Copies form values onto the entity. Notes are encrypted into NotesEnc (null when blank).
    private void Apply(WorkoutLog log, WorkoutLogViewModel model)
    {
        log.LogDate = model.LogDate;
        log.ExerciseName = model.ExerciseName.Trim();
        log.DurationMinutes = model.DurationMinutes!.Value;
        log.CaloriesBurned = model.CaloriesBurned!.Value;
        log.WorkoutPlanItemId = model.WorkoutPlanItemId;
        log.NotesEnc = string.IsNullOrWhiteSpace(model.Notes)
            ? null
            : encryption.Encrypt(model.Notes.Trim());
    }
}