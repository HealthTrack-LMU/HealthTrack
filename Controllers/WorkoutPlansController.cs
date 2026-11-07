using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Controllers;

// Workout plans (Component 5).
// Trainers create, edit and archive plans for their assigned clients (BR-03).
// Clients can only view the plans written for them. Administrators have no access (BR-08).
[Authorize(Roles = AppRoles.Trainer + "," + AppRoles.Client)]
public class WorkoutPlansController(ApplicationDbContext context, IAccessScopeService scope, IAuditService audit, NotificationService notifications) : Controller
{
    // List of plans. ScopeToCurrentUser keeps only the rows this user may see:
    // a client sees own plans, a trainer sees plans of assigned clients.
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var plans = await scope.ScopeToCurrentUser(context.WorkoutPlans.AsNoTracking(), p => p.ClientId)
            .Include(p => p.Client).Include(p => p.Trainer).Include(p => p.Items)
            .OrderByDescending(p => p.IsActive).ThenByDescending(p => p.StartDate)   // active plans first
            .ToListAsync();

        return View(plans);
    }

    // One plan in detail, with the same access check as the list.
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var plan = await scope.ScopeToCurrentUser(context.WorkoutPlans.AsNoTracking(), p => p.ClientId)
            .Include(p => p.Client).Include(p => p.Trainer).Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id);

        // A missing plan and a forbidden plan look the same, so nobody can guess ids.
        return plan is null ? Forbid() : View(plan);
    }

    // Show the empty Create form (trainers only). It starts with one empty exercise row.
    [HttpGet, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Create(string? clientId = null)
    {
        var vm = new WorkoutPlanViewModel
        {
            ClientId = clientId ?? string.Empty,
            StartDate = DateOnly.FromDateTime(DateTime.Today),
            EndDate = DateOnly.FromDateTime(DateTime.Today.AddDays(28)),
            Items = [new WorkoutPlanItemViewModel()]
        };
        await FillClientsAsync(vm);
        return View("Form", vm);
    }

    // Save a new plan (trainers only).
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Create(WorkoutPlanViewModel vm)
    {
        // BR-03: a plan for a client who is not assigned to this trainer is refused and nothing is saved.
        if (!string.IsNullOrEmpty(vm.ClientId) && !await CanPlanForAsync(vm.ClientId))
        {
            return Forbid();
        }

        // Validation failed (title, dates, exercise rows...): show the form again with the errors.
        if (!ModelState.IsValid)
        {
            await FillClientsAsync(vm);
            return View("Form", vm);
        }

        // The trainer id comes from the login, never from the form.
        var plan = new WorkoutPlan { TrainerId = scope.UserId!, ClientId = vm.ClientId };
        Apply(plan, vm);
        context.WorkoutPlans.Add(plan);

        // Plan, alert and audit row are saved in ONE transaction: if any step fails, nothing is kept.
        if (!await SaveWithAlertAsync(plan, $"A new workout plan was assigned to you: {plan.Title}.", "WorkoutPlanCreated"))
        {
            await FillClientsAsync(vm);
            return View("Form", vm);
        }

        TempData["StatusMessage"] = "Workout plan created.";
        return RedirectToAction(nameof(Details), new { id = plan.Id });
    }

    // Show the Edit form filled with the existing plan. Only the trainer who wrote it can edit.
    [HttpGet, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Edit(int id)
    {
        var me = scope.UserId;
        var plan = await context.WorkoutPlans.AsNoTracking().Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId))
        {
            return Forbid();
        }

        var vm = new WorkoutPlanViewModel
        {
            Id = plan.Id,
            ClientId = plan.ClientId,
            Title = plan.Title,
            Goal = plan.Goal,
            StartDate = plan.StartDate,
            EndDate = plan.EndDate,
            Items = plan.Items.OrderBy(i => i.DayOfWeek).Select(i => new WorkoutPlanItemViewModel
            {
                DayOfWeek = i.DayOfWeek, ExerciseName = i.ExerciseName, Sets = i.Sets, Reps = i.Reps,
                DurationMinutes = i.DurationMinutes, Notes = i.Notes
            }).ToList()
        };
        await FillClientsAsync(vm);
        return View("Form", vm);
    }

    // Save the changes of an existing plan.
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Edit(int id, WorkoutPlanViewModel vm)
    {
        var me = scope.UserId;
        var plan = await context.WorkoutPlans.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId))
        {
            return Forbid();
        }

        vm.Id = id;
        vm.ClientId = plan.ClientId;          // the client of an existing plan cannot be changed
        ModelState.Remove(nameof(vm.ClientId));
        if (!ModelState.IsValid)
        {
            await FillClientsAsync(vm);
            return View("Form", vm);
        }

        // Replace the old exercise rows with the new ones.
        context.WorkoutPlanItems.RemoveRange(plan.Items);
        plan.Items.Clear();
        Apply(plan, vm);

        // Plan, alert and audit row are saved in ONE transaction: if any step fails, nothing is kept.
        if (!await SaveWithAlertAsync(plan, $"Your workout plan was updated: {plan.Title}.", "WorkoutPlanEdited"))
        {
            await FillClientsAsync(vm);
            return View("Form", vm);
        }

        TempData["StatusMessage"] = "Workout plan updated.";
        return RedirectToAction(nameof(Details), new { id });
    }

    // Archive = hide the plan from the active list but keep it in history. Nothing is deleted.
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Archive(int id)
    {
        var me = scope.UserId;
        var plan = await context.WorkoutPlans.FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId))
        {
            return Forbid();
        }

        plan.IsActive = false;
        await context.SaveChangesAsync();
        await audit.LogAsync(me, "WorkoutPlanArchived", $"Plan {plan.Id}");

        TempData["StatusMessage"] = "Plan archived. It stays in the client's history.";
        return RedirectToAction(nameof(Index));
    }

    // True only when the client is assigned to this trainer and the account is active.
    private async Task<bool> CanPlanForAsync(string clientId) =>
        await scope.CanAccessClientAsync(clientId)
        && await context.Users.AnyAsync(u => u.Id == clientId && u.IsActive);

    // Copy the form values into the database model (plan header, then every exercise row).
    private static void Apply(WorkoutPlan plan, WorkoutPlanViewModel vm)
    {
        plan.Title = vm.Title.Trim();
        plan.Goal = string.IsNullOrWhiteSpace(vm.Goal) ? null : vm.Goal.Trim();
        plan.StartDate = vm.StartDate!.Value;
        plan.EndDate = vm.EndDate!.Value;
        foreach (var i in vm.Items)
        {
            plan.Items.Add(new WorkoutPlanItem
            {
                DayOfWeek = i.DayOfWeek,
                ExerciseName = i.ExerciseName.Trim(),
                Sets = i.Sets,
                Reps = i.Reps,
                DurationMinutes = i.DurationMinutes,
                Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes.Trim()
            });
        }
    }

    // Saves the plan, its alert to the client and the audit row in ONE transaction (REQ-NF-RELY-5.4).
    // False = nothing was kept and the form should be shown again with a friendly error.
    private async Task<bool> SaveWithAlertAsync(WorkoutPlan plan, string message, string action)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();

        if (!await TrySaveAsync())
        {
            return false;
        }

        // AddAsync returns Failed (instead of throwing) when the alert cannot be saved; leaving without Commit rolls back.
        if (await notifications.AddAsync(plan.ClientId, NotificationType.Alert, message,
                relatedType: "WorkoutPlan", relatedId: plan.Id) == AddResult.Failed)
        {
            ModelState.AddModelError(string.Empty, "The plan could not be saved. Please try again.");
            return false;
        }

        await audit.LogAsync(scope.UserId, action, $"Plan {plan.Id}");
        await transaction.CommitAsync();
        return true;
    }

    // Save, and show a friendly error instead of crashing if the database refuses.
    private async Task<bool> TrySaveAsync()
    {
        try
        {
            await context.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException)
        {
            ModelState.AddModelError(string.Empty, "The plan could not be saved. Please try again.");
            return false;
        }
    }

    // Fill the client drop-down with this trainer's active, assigned clients only.
    private async Task FillClientsAsync(WorkoutPlanViewModel vm)
    {
        var me = scope.UserId;
        vm.Clients = await context.Users.AsNoTracking().Where(u => u.TrainerId == me && u.IsActive)
            .OrderBy(u => u.FullName).Select(u => new SelectListItem(u.FullName, u.Id)).ToListAsync();
    }
}