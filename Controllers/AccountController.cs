using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Controllers;

/// <summary>Public account flows: register (Clients only, BR-01), login with lockout, logout (REQ-FUNC-1.1 to 1.5, 1.7).</summary>
[AllowAnonymous]
public class AccountController(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    ApplicationDbContext context,
    IAuditService audit,
    TimeProvider time,
    IPasswordHasher<ApplicationUser> passwordHasher,
    ILogger<AccountController> logger) : Controller
{
    // Hash of a random password nobody knows, created once. Verifying against it costs the same as a real check.
    private static string? _dummyHash;
    /// <summary>One message for every login failure so the page never reveals whether an email exists (REQ-FUNC-1.5).</summary>
    private const string GenericLoginError = "Invalid email or password.";

    [HttpGet]
    public IActionResult Register() =>
        User.Identity?.IsAuthenticated == true ? Redirect(DashboardRoutes.For(User)) : View(new RegisterViewModel());

    /// <summary>Creates a Client account and its role in one transaction; nothing else is read from the request (BR-01).</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var email = model.Email.Trim();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FullName = model.FullName.Trim(),
            DateOfBirth = model.DateOfBirth!.Value,
            Gender = model.Gender,
            HeightCm = model.HeightCm!.Value,
            PrivacyConsentAt = time.GetUtcNow().UtcDateTime,
            IsActive = true
        };

        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();

            var created = await userManager.CreateAsync(user, model.Password);
            if (!created.Succeeded)
            {
                AddIdentityErrors(created);
                return View(model);
            }

            var inRole = await userManager.AddToRoleAsync(user, AppRoles.Client);
            if (!inRole.Succeeded)
            {
                // Leaving the transaction uncommitted removes the half-created user.
                logger.LogError("Adding a new user to the Client role failed: {Errors}", string.Join(", ", inRole.Errors.Select(e => e.Code)));
                ModelState.AddModelError(string.Empty, "We couldn't create your account. Please try again.");
                return View(model);
            }

            await transaction.CommitAsync();
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "Registration failed while saving.");
            ModelState.AddModelError(string.Empty, "We couldn't create your account. Please try again.");
            return View(model);
        }

        await audit.LogAsync(user.Id, "Register");
        TempData["StatusMessage"] = "Your account has been created. You can now log in.";
        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return Redirect(DashboardRoutes.For(User));
        }

        ViewData["ReturnUrl"] = returnUrl;
        return View(new LoginViewModel());
    }

    /// <summary>Unknown email, wrong password, lockout and a deactivated account (BR-09) all show the same message and status.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = returnUrl;
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var user = await userManager.FindByEmailAsync(model.Email.Trim());
        if (user is null || !user.IsActive)
        {
            // Do the same hashing work as a real attempt so timing does not reveal whether the email is registered
            // (REQ-FUNC-1.5). A locked-out account still returns early below; that is an accepted limitation.
            var dummy = LazyInitializer.EnsureInitialized(ref _dummyHash,
                () => passwordHasher.HashPassword(new ApplicationUser(), Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))));
            passwordHasher.VerifyHashedPassword(new ApplicationUser(), dummy, model.Password);

            await audit.LogAsync(user?.Id, "LoginFailed", user is null ? "Unknown account" : "Deactivated account");
            return Failed(model);
        }

        var result = await signInManager.PasswordSignInAsync(user, model.Password, model.RememberMe, lockoutOnFailure: true);
        if (!result.Succeeded)
        {
            await audit.LogAsync(user.Id, result.IsLockedOut ? "LoginLockedOut" : "LoginFailed");
            return Failed(model);
        }

        user.LastLoginAt = DateTime.UtcNow;
        await userManager.UpdateAsync(user);
        await audit.LogAsync(user.Id, "Login");

        if (Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }

        return Redirect(DashboardRoutes.For(await userManager.GetRolesAsync(user)));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        var userId = userManager.GetUserId(User);
        await signInManager.SignOutAsync();
        if (userId is not null)
        {
            await audit.LogAsync(userId, "Logout");
        }

        return RedirectToAction(nameof(Login));
    }

    private IActionResult Failed(LoginViewModel model)
    {
        model.Password = string.Empty;
        ModelState.AddModelError(string.Empty, GenericLoginError);
        return View(model);
    }

    /// <summary>Shows Identity errors beside the field they belong to.</summary>
    private void AddIdentityErrors(IdentityResult result)
    {
        foreach (var error in result.Errors)
        {
            switch (error.Code)
            {
                case nameof(IdentityErrorDescriber.DuplicateEmail):
                case nameof(IdentityErrorDescriber.DuplicateUserName):
                    ModelState.AddModelError(nameof(RegisterViewModel.Email), "That email address is already registered.");
                    break;
                case var code when code.StartsWith("Password", StringComparison.Ordinal):
                    ModelState.AddModelError(nameof(RegisterViewModel.Password), error.Description);
                    break;
                default:
                    ModelState.AddModelError(string.Empty, "We couldn't create your account. Please check your details.");
                    break;
            }
        }
    }
}
