using HealthTrack.Services;
using HealthTrack.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Data;

/// <summary>
/// Seeds roles, the demo accounts and sample data so the application runs from a clean machine (REQ-NF-RELY-5.6).
/// Safe to run repeatedly: every step checks what already exists first. The passwords below are demo-only
/// credentials documented in the README (SRS Section 6).
/// </summary>
public static class DbSeeder
{
    private const string AdminEmail = "admin@healthtrack.local";
    private const string AdminPassword = "Admin@12345";
    private const string TrainerEmail = "trainer@healthtrack.local";
    private const string TrainerPassword = "Trainer@12345";
    private const string ClientEmail = "client@healthtrack.local";
    private const string ClientPassword = "Client@12345";

    public static async Task SeedAsync(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager,
        RoleManager<IdentityRole> roleManager,
        IEncryptionService encryption)
    {
        await SeedRolesAsync(roleManager);

        var consentedAt = DateTime.UtcNow;
        await EnsureUserAsync(userManager, AppRoles.Administrator, AdminPassword, new ApplicationUser
        {
            UserName = AdminEmail,
            Email = AdminEmail,
            EmailConfirmed = true,
            FullName = "Alex Admin",
            DateOfBirth = new DateOnly(1985, 3, 14),
            Gender = "Other",
            HeightCm = 172m,
            PrivacyConsentAt = consentedAt,
            IsActive = true
        });

        var trainer = await EnsureUserAsync(userManager, AppRoles.Trainer, TrainerPassword, new ApplicationUser
        {
            UserName = TrainerEmail,
            Email = TrainerEmail,
            EmailConfirmed = true,
            FullName = "Tara Trainer",
            DateOfBirth = new DateOnly(1988, 7, 2),
            Gender = "Female",
            HeightCm = 168m,
            Specialty = "Strength and conditioning",
            PrivacyConsentAt = consentedAt,
            IsActive = true
        });

        var client = await EnsureUserAsync(userManager, AppRoles.Client, ClientPassword, new ApplicationUser
        {
            UserName = ClientEmail,
            Email = ClientEmail,
            EmailConfirmed = true,
            FullName = "Chris Client",
            DateOfBirth = new DateOnly(1996, 11, 21),
            Gender = "Male",
            HeightCm = 175m,
            TrainerId = trainer.Id,
            PrivacyConsentAt = consentedAt,
            IsActive = true
        });

        // Keep the assignment even if the client account already existed without a trainer (BR-03).
        if (client.TrainerId != trainer.Id)
        {
            client.TrainerId = trainer.Id;
            ThrowIfFailed(await userManager.UpdateAsync(client), "assign the demo client to the demo trainer");
        }

        await SeedSampleDataAsync(context, encryption, trainer, client);
    }

    private static async Task SeedRolesAsync(RoleManager<IdentityRole> roleManager)
    {
        foreach (var role in new[] { AppRoles.Client, AppRoles.Trainer, AppRoles.Administrator })
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                ThrowIfFailed(await roleManager.CreateAsync(new IdentityRole(role)), $"create role '{role}'");
            }
        }
    }

    /// <summary>Returns the existing user with this email, or creates it (Identity hashes the password) and adds it to the role.</summary>
    private static async Task<ApplicationUser> EnsureUserAsync(
        UserManager<ApplicationUser> userManager, string role, string password, ApplicationUser template)
    {
        var existing = await userManager.FindByEmailAsync(template.Email!);
        if (existing is not null)
        {
            if (!await userManager.IsInRoleAsync(existing, role))
            {
                ThrowIfFailed(await userManager.AddToRoleAsync(existing, role), $"add {template.Email} to role '{role}'");
            }

            return existing;
        }

        ThrowIfFailed(await userManager.CreateAsync(template, password), $"create user {template.Email}");
        ThrowIfFailed(await userManager.AddToRoleAsync(template, role), $"add {template.Email} to role '{role}'");
        return template;
    }

    /// <summary>Adds one active workout plan, one active diet plan and some history for the demo client, once.</summary>
    private static async Task SeedSampleDataAsync(ApplicationDbContext context, IEncryptionService encryption, ApplicationUser trainer, ApplicationUser client)
    {
        var alreadySeeded = await context.WorkoutPlans.AnyAsync(p => p.ClientId == client.Id)
            || await context.DietPlans.AnyAsync(p => p.ClientId == client.Id);
        if (alreadySeeded)
        {
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        // Several tables are written together, so they commit or roll back together (REQ-NF-RELY-5.4).
        await using var transaction = await context.Database.BeginTransactionAsync();

        var workoutPlan = new WorkoutPlan
        {
            TrainerId = trainer.Id,
            ClientId = client.Id,
            Title = "Beginner strength plan",
            Goal = "Build a base of strength and consistency",
            StartDate = today.AddDays(-30),
            EndDate = today.AddDays(30),
            IsActive = true,
            Items =
            {
                new WorkoutPlanItem { DayOfWeek = DayOfWeek.Monday, ExerciseName = "Squats", Sets = 3, Reps = 10, Notes = "Controlled tempo" },
                new WorkoutPlanItem { DayOfWeek = DayOfWeek.Wednesday, ExerciseName = "Push-ups", Sets = 3, Reps = 12 },
                new WorkoutPlanItem { DayOfWeek = DayOfWeek.Friday, ExerciseName = "Treadmill run", DurationMinutes = 30 },
                new WorkoutPlanItem { DayOfWeek = DayOfWeek.Saturday, ExerciseName = "Plank", Sets = 3, DurationMinutes = 2 }
            }
        };

        var dietPlan = new DietPlan
        {
            TrainerId = trainer.Id,
            ClientId = client.Id,
            Title = "Balanced maintenance diet",
            DailyCalorieTarget = 2200,
            StartDate = today.AddDays(-30),
            EndDate = today.AddDays(30),
            IsActive = true,
            Items =
            {
                new DietPlanItem { MealType = MealType.Breakfast, Description = "Oats with banana and milk", Calories = 450, ProteinG = 18m, CarbsG = 70m, FatG = 10m },
                new DietPlanItem { MealType = MealType.Lunch, Description = "Grilled chicken, rice and vegetables", Calories = 700, ProteinG = 45m, CarbsG = 80m, FatG = 18m },
                new DietPlanItem { MealType = MealType.Dinner, Description = "Baked fish with sweet potato", Calories = 650, ProteinG = 40m, CarbsG = 60m, FatG = 20m },
                new DietPlanItem { MealType = MealType.Snack, Description = "Greek yoghurt and almonds", Calories = 250, ProteinG = 15m, CarbsG = 15m, FatG = 12m }
            }
        };

        context.WorkoutPlans.Add(workoutPlan);
        context.DietPlans.Add(dietPlan);
        await context.SaveChangesAsync();

        var squats = workoutPlan.Items.First(i => i.ExerciseName == "Squats");
        var run = workoutPlan.Items.First(i => i.ExerciseName == "Treadmill run");
        var breakfast = dietPlan.Items.First(i => i.MealType == MealType.Breakfast);
        var lunch = dietPlan.Items.First(i => i.MealType == MealType.Lunch);

        // Encrypted columns are written through IEncryptionService so seeded rows are ciphertext (REQ-NF-SEC-3.3).
        context.WorkoutLogs.AddRange(
            new WorkoutLog { ClientId = client.Id, WorkoutPlanItemId = squats.Id, ExerciseName = "Squats", LogDate = today.AddDays(-7), DurationMinutes = 30, CaloriesBurned = 220, NotesEnc = encryption.Encrypt("Felt strong, good depth.") },
            new WorkoutLog { ClientId = client.Id, WorkoutPlanItemId = run.Id, ExerciseName = "Treadmill run", LogDate = today.AddDays(-5), DurationMinutes = 30, CaloriesBurned = 320, NotesEnc = encryption.Encrypt("Steady pace, easy breathing.") },
            new WorkoutLog { ClientId = client.Id, ExerciseName = "Cycling", LogDate = today.AddDays(-3), DurationMinutes = 45, CaloriesBurned = 380 },
            new WorkoutLog { ClientId = client.Id, ExerciseName = "Yoga", LogDate = today.AddDays(-1), DurationMinutes = 40, CaloriesBurned = 150 });

        context.MealLogs.AddRange(
            new MealLog { ClientId = client.Id, DietPlanItemId = breakfast.Id, MealType = MealType.Breakfast, Description = "Oats with banana and milk", Calories = 450, LogDate = today.AddDays(-2) },
            new MealLog { ClientId = client.Id, DietPlanItemId = lunch.Id, MealType = MealType.Lunch, Description = "Grilled chicken, rice and vegetables", Calories = 720, LogDate = today.AddDays(-2) },
            new MealLog { ClientId = client.Id, MealType = MealType.Dinner, Description = "Vegetable curry with rice", Calories = 680, LogDate = today.AddDays(-2) },
            new MealLog { ClientId = client.Id, MealType = MealType.Snack, Description = "Apple and peanut butter", Calories = 220, LogDate = today.AddDays(-1) });

        context.HealthMeasurements.AddRange(
            new HealthMeasurement { ClientId = client.Id, MeasuredOn = today.AddDays(-28), WeightKg = 82.0m, HeightCm = 175m, BloodPressureEnc = encryption.Encrypt("122/80"), HeartRateEnc = encryption.Encrypt("72") },
            new HealthMeasurement { ClientId = client.Id, MeasuredOn = today.AddDays(-21), WeightKg = 81.4m, HeightCm = 175m, BloodPressureEnc = encryption.Encrypt("120/79"), HeartRateEnc = encryption.Encrypt("70") },
            new HealthMeasurement { ClientId = client.Id, MeasuredOn = today.AddDays(-14), WeightKg = 80.9m, HeightCm = 175m },
            new HealthMeasurement { ClientId = client.Id, MeasuredOn = today.AddDays(-7), WeightKg = 80.2m, HeightCm = 175m });

        await context.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    /// <summary>Fails loudly so a broken seed never goes unnoticed.</summary>
    private static void ThrowIfFailed(IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Seeding failed to {action}: " + string.Join("; ", result.Errors.Select(e => $"{e.Code}: {e.Description}")));
        }
    }
}
