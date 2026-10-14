using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Controllers;

/// <summary>Administrator-only account management; this stage has only staff creation (REQ-FUNC-1.3).</summary>
[Authorize(Roles = AppRoles.Administrator)]
[Route("Admin/Users")]
public class AdminUsersController(
    UserManager<ApplicationUser> userManager,
    ApplicationDbContext context,
    IAuditService audit,
    ILogger<AdminUsersController> logger) : Controller
{
    private const string CreateFailed = "We couldn't create the account. Please try again.";

    [HttpGet("Create")]
    public IActionResult Create() => View(new CreateStaffViewModel());

    /// <summary>Creates the user and its role in one transaction, so a failed role assignment leaves no orphan user.</summary>
    [HttpPost("Create"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateStaffViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return Redisplay(model);
        }

        var email = model.Email.Trim();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FullName = model.FullName.Trim(),
            Specialty = model.Role == AppRoles.Trainer ? model.Specialty!.Trim() : null,
            IsActive = true
        };
        PlaceholderProfile.Apply(user);

        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();

            var created = await userManager.CreateAsync(user, model.TemporaryPassword);
            if (!created.Succeeded)
            {
                AddIdentityErrors(created);
                return Redisplay(model);
            }

            var inRole = await userManager.AddToRoleAsync(user, model.Role);
            if (!inRole.Succeeded)
            {
                // Leaving the transaction uncommitted removes the half-created user.
                logger.LogError("Adding a new staff user to a role failed: {Errors}", string.Join(", ", inRole.Errors.Select(e => e.Code)));
                ModelState.AddModelError(string.Empty, CreateFailed);
                return Redisplay(model);
            }

            await transaction.CommitAsync();
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "Creating a staff account failed while saving.");
            ModelState.AddModelError(string.Empty, CreateFailed);
            return Redisplay(model);
        }

        await audit.LogAsync(userManager.GetUserId(User), "AdminCreateUser", $"Created user {user.Id} as {model.Role}");
        TempData["StatusMessage"] = $"{model.Role} account created.";
        return Redirect(DashboardRoutes.Admin);
    }

    /// <summary>Shows the form again without echoing the temporary password.</summary>
    private IActionResult Redisplay(CreateStaffViewModel model)
    {
        model.TemporaryPassword = string.Empty;
        return View(model);
    }

    private void AddIdentityErrors(IdentityResult result)
    {
        foreach (var error in result.Errors)
        {
            switch (error.Code)
            {
                case nameof(IdentityErrorDescriber.DuplicateEmail):
                case nameof(IdentityErrorDescriber.DuplicateUserName):
                    ModelState.AddModelError(nameof(CreateStaffViewModel.Email), "That email address is already registered.");
                    break;
                case var code when code.StartsWith("Password", StringComparison.Ordinal):
                    ModelState.AddModelError(nameof(CreateStaffViewModel.TemporaryPassword), error.Description);
                    break;
                default:
                    ModelState.AddModelError(string.Empty, CreateFailed);
                    break;
            }
        }
    }
}
