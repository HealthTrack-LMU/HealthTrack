using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

// Diet plans: a Trainer writes them for assigned clients, a Client only views their own.
// Administrators are blocked because they must not see personal data (BR-08).
// The rules and queries live in PlanService; this controller only picks the response.
[Authorize(Roles = AppRoles.Trainer + "," + AppRoles.Client)]
public class DietPlansController(PlanService plans) : Controller
{
    // List of plans the current user may see.
    [HttpGet]
    public async Task<IActionResult> Index() => View(await plans.ListDietPlansAsync());

    // One plan with all its meals. Missing and not-allowed give the same answer, so nobody can guess ids.
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var plan = await plans.GetDietPlanAsync(id);
        return plan is null ? Forbid() : View(plan);
    }

    // Show the empty create form with sensible defaults (4 weeks, 2000 kcal, one meal row).
    [HttpGet, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Create(string? clientId = null)
    {
        // BR-03: a shortcut for a client who is not an active, assigned client of this trainer is refused (same check as the POST).
        if (!string.IsNullOrEmpty(clientId) && !await plans.CanPlanForAsync(clientId))
        {
            return Forbid();
        }

        var vm = new DietPlanViewModel
        {
            ClientId = clientId ?? string.Empty,
            StartDate = DateOnly.FromDateTime(DateTime.Today),
            EndDate = DateOnly.FromDateTime(DateTime.Today.AddDays(28)),
            DailyCalorieTarget = 2000,
            Items = [new DietPlanItemViewModel()]
        };
        vm.Clients = await plans.GetClientOptionsAsync();
        return View("Form", vm);
    }

    // Save a new plan.
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Create(DietPlanViewModel vm)
    {
        // BR-03: a client who is not assigned to this trainer is refused and nothing is saved.
        if (!string.IsNullOrEmpty(vm.ClientId) && !await plans.CanPlanForAsync(vm.ClientId))
        {
            return Forbid();
        }

        // Validation errors (for example calorie target 100): show the form again, save nothing.
        if (!ModelState.IsValid)
        {
            vm.Clients = await plans.GetClientOptionsAsync();
            return View("Form", vm);
        }

        var result = await plans.CreateDietPlanAsync(vm);
        if (result.Outcome == ServiceOutcome.Forbidden) return Forbid();
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Message!);
            vm.Clients = await plans.GetClientOptionsAsync();
            return View("Form", vm);
        }

        TempData["StatusMessage"] = "Diet plan created.";
        return RedirectToAction(nameof(Details), new { id = result.Id });
    }

    // Show the edit form filled with the saved plan. Only the trainer who wrote it can edit.
    [HttpGet, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Edit(int id)
    {
        var vm = await plans.GetDietPlanForEditAsync(id);
        if (vm is null) return Forbid();

        vm.Clients = await plans.GetClientOptionsAsync();
        return View("Form", vm);
    }

    // Save the changes to an existing plan.
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Edit(int id, DietPlanViewModel vm)
    {
        var clientId = await plans.FindEditableDietClientIdAsync(id);
        if (clientId is null) return Forbid();

        vm.Id = id;
        vm.ClientId = clientId; // the client of an existing plan cannot be changed
        ModelState.Remove(nameof(vm.ClientId));
        if (!ModelState.IsValid)
        {
            vm.Clients = await plans.GetClientOptionsAsync();
            return View("Form", vm);
        }

        var result = await plans.EditDietPlanAsync(id, vm);
        if (result.Outcome == ServiceOutcome.Forbidden) return Forbid();
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Message!);
            vm.Clients = await plans.GetClientOptionsAsync();
            return View("Form", vm);
        }

        TempData["StatusMessage"] = "Diet plan updated.";
        return RedirectToAction(nameof(Details), new { id });
    }

    // Archive instead of delete, so the client's history stays complete.
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Archive(int id)
    {
        var result = await plans.ArchiveDietPlanAsync(id);
        if (result.Outcome == ServiceOutcome.Forbidden) return Forbid();
        if (!result.Succeeded)
        {
            TempData["ErrorMessage"] = result.Message;
            return RedirectToAction(nameof(Index));
        }

        TempData["StatusMessage"] = "Plan archived. It stays in the client's history.";
        return RedirectToAction(nameof(Index));
    }
}
