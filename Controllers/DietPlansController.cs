using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Controllers;

// Diet plans: a Trainer writes them for assigned clients, a Client only views their own.
// Administrators are blocked because they must not see personal data (BR-08).
[Authorize(Roles = AppRoles.Trainer + "," + AppRoles.Client)]
public class DietPlansController(ApplicationDbContext context, IAccessScopeService scope, IAuditService audit, NotificationService notifications) : Controller
{
    // List of plans. The scope service shows trainers their clients' plans and clients their own.
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var plans = await scope.ScopeToCurrentUser(context.DietPlans.AsNoTracking(), p => p.ClientId)
            .Include(p => p.Client).Include(p => p.Trainer).Include(p => p.Items)
            .OrderByDescending(p => p.IsActive).ThenByDescending(p => p.StartDate)
            .ToListAsync();

        return View(plans);
    }

    // One plan with all its meals.
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var plan = await scope.ScopeToCurrentUser(context.DietPlans.AsNoTracking(), p => p.ClientId)
            .Include(p => p.Client).Include(p => p.Trainer).Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id);

        // Missing and not-allowed give the same answer, so nobody can guess ids.
        return plan is null ? Forbid() : View(plan);
    }

    // Show the empty create form with sensible defaults (4 weeks, 2000 kcal, one meal row).
    [HttpGet, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Create(string? clientId = null)
    {
        var vm = new DietPlanViewModel
        {
            ClientId = clientId ?? string.Empty,
            StartDate = DateOnly.FromDateTime(DateTime.Today),
            EndDate = DateOnly.FromDateTime(DateTime.Today.AddDays(28)),
            DailyCalorieTarget = 2000,
            Items = [new DietPlanItemViewModel()]
        };
        await FillClientsAsync(vm);
        return View("Form", vm);
    }

    // Save a new plan.
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Create(DietPlanViewModel vm)
    {
        // BR-03: a client who is not assigned to this trainer is refused and nothing is saved.
        if (!string.IsNullOrEmpty(vm.ClientId) && !await CanPlanForAsync(vm.ClientId))
        {
            return Forbid();
        }

        // Validation errors (for example calorie target 100): show the form again, save nothing.
        if (!ModelState.IsValid)
        {
            await FillClientsAsync(vm);
            return View("Form", vm);
        }

        // Plan and its meal items are added together, so one SaveChanges stores both in one transaction.
        var plan = new DietPlan { TrainerId = scope.UserId!, ClientId = vm.ClientId };
        Apply(plan, vm);
        context.DietPlans.Add(plan);

        // Plan, alert and audit row are saved in ONE transaction: if any step fails, nothing is kept.
        if (!await SaveWithAlertAsync(plan, vm, $"A new diet plan was assigned to you: {plan.Title}.", "DietPlanCreated"))
        {
            await FillClientsAsync(vm);
            return View("Form", vm);
        }

        TempData["StatusMessage"] = "Diet plan created.";
        return RedirectToAction(nameof(Details), new { id = plan.Id });
    }

    // Show the edit form filled with the saved plan. Only the trainer who wrote it can edit.
    [HttpGet, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Edit(int id)
    {
        var me = scope.UserId;
        var plan = await context.DietPlans.AsNoTracking().Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId))
        {
            return Forbid();
        }

        var vm = new DietPlanViewModel
        {
            Id = plan.Id,
            ClientId = plan.ClientId,
            Title = plan.Title,
            DailyCalorieTarget = plan.DailyCalorieTarget,
            StartDate = plan.StartDate,
            EndDate = plan.EndDate,
            Items = plan.Items.OrderBy(i => i.MealType).Select(i => new DietPlanItemViewModel
            {
                MealType = i.MealType, Description = i.Description, Calories = i.Calories,
                ProteinG = i.ProteinG, CarbsG = i.CarbsG, FatG = i.FatG
            }).ToList()
        };
        await FillClientsAsync(vm);
        return View("Form", vm);
    }

    // Save the changes to an existing plan.
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Edit(int id, DietPlanViewModel vm)
    {
        var me = scope.UserId;
        var plan = await context.DietPlans.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId))
        {
            return Forbid();
        }

        vm.Id = id;
        vm.ClientId = plan.ClientId; // the client of an existing plan cannot be changed
        ModelState.Remove(nameof(vm.ClientId));
        if (!ModelState.IsValid)
        {
            await FillClientsAsync(vm);
            return View("Form", vm);
        }

        // Replace the old meal rows with the ones from the form.
        context.DietPlanItems.RemoveRange(plan.Items);
        plan.Items.Clear();
        Apply(plan, vm);

        // Plan, alert and audit row are saved in ONE transaction: if any step fails, nothing is kept.
        if (!await SaveWithAlertAsync(plan, vm, $"Your diet plan was updated: {plan.Title}.", "DietPlanEdited"))
        {
            await FillClientsAsync(vm);
            return View("Form", vm);
        }

        TempData["StatusMessage"] = "Diet plan updated.";
        return RedirectToAction(nameof(Details), new { id });
    }

    // Archive instead of delete, so the client's history stays complete.
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Archive(int id)
    {
        var me = scope.UserId;
        var plan = await context.DietPlans.FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId))
        {
            return Forbid();
        }

        plan.IsActive = false;
        await context.SaveChangesAsync();
        await audit.LogAsync(me, "DietPlanArchived", $"Plan {plan.Id}");

        TempData["StatusMessage"] = "Plan archived. It stays in the client's history.";
        return RedirectToAction(nameof(Index));
    }

    // The client must be one of this trainer's active, assigned clients.
    private async Task<bool> CanPlanForAsync(string clientId) =>
        await scope.CanAccessClientAsync(clientId)
        && await context.Users.AnyAsync(u => u.Id == clientId && u.IsActive);

    // Copy the form values into the plan and add one DietPlanItem per meal row.
    private static void Apply(DietPlan plan, DietPlanViewModel vm)
    {
        plan.Title = vm.Title.Trim();
        plan.DailyCalorieTarget = vm.DailyCalorieTarget!.Value;
        plan.StartDate = vm.StartDate!.Value;
        plan.EndDate = vm.EndDate!.Value;
        foreach (var i in vm.Items)
        {
            plan.Items.Add(new DietPlanItem
            {
                MealType = i.MealType,
                Description = i.Description.Trim(),
                Calories = i.Calories,
                ProteinG = i.ProteinG,
                CarbsG = i.CarbsG,
                FatG = i.FatG
            });
        }
    }

    // Saves the plan, its alert to the client and the audit row in ONE transaction (REQ-NF-RELY-5.4).
    // False = nothing was kept and the form should be shown again with a friendly error.
    private async Task<bool> SaveWithAlertAsync(DietPlan plan, DietPlanViewModel vm, string message, string action)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();

        if (!await TrySaveAsync(vm))
        {
            return false;
        }

        // AddAsync returns Failed (instead of throwing) when the alert cannot be saved; leaving without Commit rolls back.
        if (await notifications.AddAsync(plan.ClientId, NotificationType.Alert, message,
                relatedType: "DietPlan", relatedId: plan.Id) == AddResult.Failed)
        {
            ModelState.AddModelError(string.Empty, "The plan could not be saved. Please try again.");
            return false;
        }

        await audit.LogAsync(scope.UserId, action, $"Plan {plan.Id}");
        await transaction.CommitAsync();
        return true;
    }

    // Save, and if the database refuses, show a friendly error instead of crashing.
    private async Task<bool> TrySaveAsync(DietPlanViewModel vm)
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

    // Fill the client dropdown with this trainer's active clients.
    private async Task FillClientsAsync(DietPlanViewModel vm)
    {
        var me = scope.UserId;
        vm.Clients = await context.Users.AsNoTracking().Where(u => u.TrainerId == me && u.IsActive)
            .OrderBy(u => u.FullName).Select(u => new SelectListItem(u.FullName, u.Id)).ToListAsync();
    }
}