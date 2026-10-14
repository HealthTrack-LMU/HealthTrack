using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>Profile and password page for any signed-in user (SRS 4.1 /Manage, REQ-FUNC-1.8).</summary>
[Authorize]
public class ManageController(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    IAuditService audit) : Controller
{
    [HttpGet]
    public IActionResult Index() => View(new ChangePasswordViewModel());

    /// <summary>Changes the signed-in user's own password; the user comes from the cookie, never from the form.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(ChangePasswordViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return Redisplay(model);
        }

        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        var result = await userManager.ChangePasswordAsync(user, model.CurrentPassword, model.NewPassword);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                var field = error.Code == nameof(IdentityErrorDescriber.PasswordMismatch)
                    ? nameof(ChangePasswordViewModel.CurrentPassword)
                    : error.Code.StartsWith("Password", StringComparison.Ordinal) ? nameof(ChangePasswordViewModel.NewPassword) : string.Empty;
                ModelState.AddModelError(field, error.Description);
            }

            await audit.LogAsync(user.Id, "ChangePasswordFailed");
            return Redisplay(model);
        }

        // The new hash changes the security stamp; refresh the cookie so this session stays signed in.
        await signInManager.RefreshSignInAsync(user);
        await audit.LogAsync(user.Id, "ChangePassword");
        TempData["StatusMessage"] = "Your password has been changed.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Shows the form again without echoing any password back.</summary>
    private IActionResult Redisplay(ChangePasswordViewModel model)
    {
        model.CurrentPassword = model.NewPassword = model.ConfirmNewPassword = string.Empty;
        return View(model);
    }
}
