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
    public async Task<IActionResult> Index()
    {
        await LoadRemindersAsync();
        return View(new ChangePasswordViewModel());
    }

    /// <summary>Saves the three reminder switches of the signed-in user (REQ-FUNC-8.5); only those three values are read from the form.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Reminders(ReminderSettingsViewModel model)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return Challenge();
        }

        user.WorkoutReminders = model.WorkoutReminders;
        user.MealReminders = model.MealReminders;
        user.AppointmentReminders = model.AppointmentReminders;

        var result = await userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            TempData["ReminderError"] = "Your reminder settings could not be saved. Please try again.";
            return RedirectToAction(nameof(Index));
        }

        await audit.LogAsync(user.Id, "ReminderSettingsChanged",
            $"Workout={OnOff(model.WorkoutReminders)}, Meal={OnOff(model.MealReminders)}, Appointment={OnOff(model.AppointmentReminders)}");
        TempData["ReminderStatus"] = "Your reminder settings have been saved.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Changes the signed-in user's own password; the user comes from the cookie, never from the form.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(ChangePasswordViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return await RedisplayAsync(model);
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
            return await RedisplayAsync(model);
        }

        // The new hash changes the security stamp; refresh the cookie so this session stays signed in.
        await signInManager.RefreshSignInAsync(user);
        await audit.LogAsync(user.Id, "ChangePassword");
        TempData["StatusMessage"] = "Your password has been changed.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Shows the form again without echoing any password back; the reminder card keeps its stored values.</summary>
    private async Task<IActionResult> RedisplayAsync(ChangePasswordViewModel model)
    {
        model.CurrentPassword = model.NewPassword = model.ConfirmNewPassword = string.Empty;
        await LoadRemindersAsync();
        return View(model);
    }

    /// <summary>Puts the user's stored reminder switches where the reminder card reads them.</summary>
    private async Task LoadRemindersAsync()
    {
        var user = await userManager.GetUserAsync(User);
        ViewData["Reminders"] = new ReminderSettingsViewModel
        {
            WorkoutReminders = user?.WorkoutReminders ?? true,
            MealReminders = user?.MealReminders ?? true,
            AppointmentReminders = user?.AppointmentReminders ?? true
        };
    }

    private static string OnOff(bool on) => on ? "on" : "off";
}
