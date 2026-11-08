using System.Security.Claims;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>
/// Administrator-only account management (REQ-FUNC-1.3, 4.2 to 4.5): user list, staff creation, deactivate and reactivate,
/// and trainer assignment. It only binds, calls AdminUserService and chooses the response.
/// </summary>
[Authorize(Roles = AppRoles.Administrator)]
[Route("Admin/Users")]
public class AdminUsersController(AdminUserService service) : Controller
{
    private string CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

    /// <summary>The searchable, filterable list of accounts, 10 per page, with the "Clients without a trainer" panel.</summary>
    [HttpGet("")]
    public async Task<IActionResult> Index(string? search, string? role, string? status, int page = 1) =>
        View(await service.GetListAsync(search, role, status, page, CurrentUserId));

    [HttpGet("Create")]
    public IActionResult Create() => View(new CreateStaffViewModel());

    [HttpPost("Create"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateStaffViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return Redisplay(model);
        }

        var result = await service.CreateStaffAsync(CurrentUserId, model);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Field, error.Message);
            }

            return Redisplay(model);
        }

        TempData["StatusMessage"] = $"{model.Role} account created.";
        return Redirect(DashboardRoutes.Admin);
    }

    [HttpPost("{id}/Deactivate"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Deactivate(string id, AdminUserActionViewModel model) =>
        Respond(await service.DeactivateAsync(CurrentUserId, id), model);

    [HttpPost("{id}/Reactivate"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Reactivate(string id, AdminUserActionViewModel model) =>
        Respond(await service.ReactivateAsync(CurrentUserId, id), model);

    /// <summary>Assigns or reassigns a Client to the chosen Trainer (form field trainerId).</summary>
    [HttpPost("{id}/Assign"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Assign(string id, AssignTrainerViewModel model)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Choose a trainer.";
            return BackToList(model);
        }

        return Respond(await service.AssignAsync(CurrentUserId, id, model.SelectedTrainerId!), model);
    }

    [HttpPost("{id}/Unassign"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Unassign(string id, AdminUserActionViewModel model) =>
        Respond(await service.UnassignAsync(CurrentUserId, id), model);

    // Unknown id is the 404 page; otherwise the message is shown on the list with the filters kept.
    private IActionResult Respond(AdminActionResult result, AdminUserActionViewModel model)
    {
        if (result.Outcome == AdminActionOutcome.NotFound)
        {
            return NotFound();
        }

        TempData[result.Outcome is AdminActionOutcome.Refused or AdminActionOutcome.Failed ? "ErrorMessage" : "StatusMessage"] = result.Message;
        return BackToList(model);
    }

    private IActionResult BackToList(AdminUserActionViewModel model) =>
        RedirectToAction(nameof(Index), new { search = model.Search, role = model.RoleFilter, status = model.StatusFilter, page = model.Page });

    /// <summary>Shows the form again without echoing the temporary password.</summary>
    private IActionResult Redisplay(CreateStaffViewModel model)
    {
        model.TemporaryPassword = string.Empty;
        return View(model);
    }
}
