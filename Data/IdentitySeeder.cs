using HealthTrack.Models;
using Microsoft.AspNetCore.Identity;

namespace HealthTrack.Data;

/// <summary>
/// Idempotently creates the roles and, when user-secrets provide SeedAdmin:Email and SeedAdmin:Password, one
/// Administrator account. Without both keys no admin is created and a warning is logged; there is no default password.
/// </summary>
public class IdentitySeeder
{
    public static async Task SeedAsync(
        RoleManager<IdentityRole> roleManager,
        UserManager<ApplicationUser> userManager,
        IConfiguration configuration,
        ILogger<IdentitySeeder> logger)
    {
        foreach (var role in new[] { AppRoles.Client, AppRoles.Trainer, AppRoles.Administrator })
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                ThrowIfFailed(await roleManager.CreateAsync(new IdentityRole(role)), $"create role '{role}'");
            }
        }

        var email = configuration["SeedAdmin:Email"];
        var password = configuration["SeedAdmin:Password"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning("SeedAdmin:Email or SeedAdmin:Password is not set (dotnet user-secrets); no seed administrator was created.");
            return;
        }

        var admin = await userManager.FindByEmailAsync(email);
        if (admin is null)
        {
            // Required profile fields get neutral placeholders; the admin can be edited later.
            admin = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                FullName = "Seed Administrator",
                DateOfBirth = new DateOnly(1990, 1, 1),
                Gender = "Other",
                HeightCm = 170m,
                PrivacyConsentAt = DateTime.UtcNow,
                IsActive = true
            };
            ThrowIfFailed(await userManager.CreateAsync(admin, password), "create the seed administrator");
        }

        if (!await userManager.IsInRoleAsync(admin, AppRoles.Administrator))
        {
            ThrowIfFailed(await userManager.AddToRoleAsync(admin, AppRoles.Administrator), "add the seed administrator to its role");
        }
    }

    private static void ThrowIfFailed(IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Seeding failed to {action}: " + string.Join("; ", result.Errors.Select(e => e.Code)));
        }
    }
}
