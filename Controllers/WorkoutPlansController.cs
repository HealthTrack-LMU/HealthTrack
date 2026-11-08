using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

// Workout plans (Component 5).
// Trainers create, edit and archive plans for their assigned clients (BR-03).
// Clients can only view the plans written for them. Administrators have no access (BR-08).
// The rules and queries live in PlanService; this controller only picks the response.
[Authorize(Roles = AppRoles.Trainer + "," + AppRoles.Client)]
public class WorkoutPlansController(PlanService plans) : Controller
{
    // List of plans the current user may see.
    [HttpGet]
    public async Task<IActionResult> Index() => View(await plans.ListWorkoutPlansAsync());

    // One plan in detail. A missing plan and a forbidden plan look the same, so nobody can guess ids.
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var plan = await plans.GetWorkoutPlanAsync(id);
        return plan is null ? Forbid() : View(plan);
    }

    // Show the empty Create form (trainers only). It starts with one empty exercise row.
    [HttpGet, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Create(string? clientId = null)
    {
        // BR-03: a shortcut for a client who is not an active, assigned client of this trainer is refused (same check as the POST).
        if (!string.IsNullOrEmpty(clientId) && !await plans.CanPlanForAsync(clientId))
        {
            return Forbid();
        }

        var vm = new WorkoutPlanViewModel
        {
            ClientId = clientId ?? string.Empty,
            StartDate = DateOnly.FromDateTime(DateTime.Today),
            EndDate = DateOnly.FromDateTime(DateTime.Today.AddDays(28)),
            Items = [new WorkoutPlanItemViewModel()]
        };
        vm.Clients = await plans.GetClientOptionsAsync();
        return View("Form", vm);
    }

    // Save a new plan (trainers only).
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Create(WorkoutPlanViewModel vm)
    {
        // BR-03: a plan for a client who is not assigned to this trainer is refused and nothing is saved.
        if (!string.IsNullOrEmpty(vm.ClientId) && !await plans.CanPlanForAsync(vm.ClientId))
        {
            return Forbid();
        }

        // Validation failed (title, dates, exercise rows...): show the form again with the errors.
        if (!ModelState.IsValid)
        {
            vm.Clients = await plans.GetClientOptionsAsync();
            return View("Form", vm);
        }

        var result = await plans.CreateWorkoutPlanAsync(vm);
        if (result.Outcome == ServiceOutcome.Forbidden) return Forbid();
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Message!);
            vm.Clients = await plans.GetClientOptionsAsync();
            return View("Form", vm);
        }

        TempData["StatusMessage"] = "Workout plan created.";
        return RedirectToAction(nameof(Details), new { id = result.Id });
    }

    // Show the Edit form filled with the existing plan. Only the trainer who wrote it can edit.
    [HttpGet, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Edit(int id)
    {
        var vm = await plans.GetWorkoutPlanForEditAsync(id);
        if (vm is null) return Forbid();

        vm.Clients = await plans.GetClientOptionsAsync();
        return View("Form", vm);
    }

    // Save the changes of an existing plan.
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Edit(int id, WorkoutPlanViewModel vm)
    {
        var clientId = await plans.FindEditableWorkoutClientIdAsync(id);
        if (clientId is null) return Forbid();

        vm.Id = id;
        vm.ClientId = clientId;          // the client of an existing plan cannot be changed
        ModelState.Remove(nameof(vm.ClientId));
        if (!ModelState.IsValid)
        {
            vm.Clients = await plans.GetClientOptionsAsync();
            return View("Form", vm);
        }

        var result = await plans.EditWorkoutPlanAsync(id, vm);
        if (result.Outcome == ServiceOutcome.Forbidden) return Forbid();
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Message!);
            vm.Clients = await plans.GetClientOptionsAsync();
            return View("Form", vm);
        }

        TempData["StatusMessage"] = "Workout plan updated.";
        return RedirectToAction(nameof(Details), new { id });
    }

    // Archive = hide the plan from the active list but keep it in history. Nothing is deleted.
    [HttpPost, Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Archive(int id)
    {
        var result = await plans.ArchiveWorkoutPlanAsync(id);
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
