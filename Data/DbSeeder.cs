using HealthTrack.Services;
using HealthTrack.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Data;

/// <summary>
/// Seeds roles, the demo accounts and demo data so the application runs from a clean machine (REQ-NF-RELY-5.6).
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
        await SeedDemoExtrasAsync(context, userManager, encryption, trainer, client);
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

    // ---- Demo extras for the viva: every dashboard state in one run (appended after the original sample data) ----

    private const string DanaEmail = "dana.client@healthtrack.local";
    private const string EliEmail = "eli.client@healthtrack.local";
    private const string UmaEmail = "uma.client@healthtrack.local";
    private const string GusEmail = "gus.client@healthtrack.local";
    private const string NiaEmail = "nia.client@healthtrack.local";
    private const string SamEmail = "sam.trainer@healthtrack.local";

    /// <summary>
    /// Adds the demo users and their data once: a high-adherence client (Dana), a low-adherence client (Eli), an unassigned
    /// active client (Uma), a deactivated assigned client (Gus), a second trainer (Sam) with a client (Nia), 90 days of logs and
    /// measurements, appointments in every status, feedback with unread alerts and some audit rows. The extras exist once Dana
    /// does; they are written in ONE transaction, so a failure leaves nothing half-seeded and a repeat run changes nothing.
    /// Dates are relative to the day of the first run (local date, like the application); reset the database to refresh them.
    /// </summary>
    private static async Task SeedDemoExtrasAsync(
        ApplicationDbContext context, UserManager<ApplicationUser> userManager, IEncryptionService encryption,
        ApplicationUser tara, ApplicationUser chris)
    {
        if (await userManager.FindByEmailAsync(DanaEmail) is not null)
        {
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        var utcMidnight = DateTime.UtcNow.Date;
        var consentedAt = DateTime.UtcNow;
        var admin = await userManager.FindByEmailAsync(AdminEmail);

        await using var transaction = await context.Database.BeginTransactionAsync();

        ApplicationUser Template(string email, string name, string gender, decimal height, DateOnly born) => new()
        {
            UserName = email, Email = email, EmailConfirmed = true, FullName = name, DateOfBirth = born, Gender = gender,
            HeightCm = height, PrivacyConsentAt = consentedAt, IsActive = true
        };

        var sam = Template(SamEmail, "Sam Trainer", "Male", 180m, new DateOnly(1990, 5, 9));
        sam.Specialty = "Endurance and mobility";
        sam = await EnsureUserAsync(userManager, AppRoles.Trainer, TrainerPassword, sam);

        var danaTemplate = Template(DanaEmail, "Dana Client", "Female", 168m, new DateOnly(1993, 2, 17));
        danaTemplate.TrainerId = tara.Id;
        var eliTemplate = Template(EliEmail, "Eli Client", "Male", 180m, new DateOnly(1999, 8, 30));
        eliTemplate.TrainerId = tara.Id;
        var umaTemplate = Template(UmaEmail, "Uma Unassigned", "Female", 165m, new DateOnly(1991, 12, 3));
        var gusTemplate = Template(GusEmail, "Gus Gone", "Male", 178m, new DateOnly(1987, 4, 25));
        gusTemplate.TrainerId = tara.Id;
        gusTemplate.IsActive = false;   // deactivated, never deleted: the history below stays (BR-09)
        var niaTemplate = Template(NiaEmail, "Nia Client", "Female", 162m, new DateOnly(1995, 6, 11));
        niaTemplate.TrainerId = sam.Id;

        var dana = await EnsureUserAsync(userManager, AppRoles.Client, ClientPassword, danaTemplate);
        var eli = await EnsureUserAsync(userManager, AppRoles.Client, ClientPassword, eliTemplate);
        var uma = await EnsureUserAsync(userManager, AppRoles.Client, ClientPassword, umaTemplate);
        var gus = await EnsureUserAsync(userManager, AppRoles.Client, ClientPassword, gusTemplate);
        var nia = await EnsureUserAsync(userManager, AppRoles.Client, ClientPassword, niaTemplate);

        DateOnly Ago(int days) => today.AddDays(-days);
        string Enc(string text) => encryption.Encrypt(text)!;

        // ---- plans ----
        var danaPlan = new WorkoutPlan
        {
            TrainerId = tara.Id, ClientId = dana.Id, Title = "Daily movement plan", Goal = "Move every day", StartDate = Ago(30), EndDate = today.AddDays(30), IsActive = true
        };
        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            danaPlan.Items.Add(new WorkoutPlanItem { DayOfWeek = day, ExerciseName = $"{day} session", DurationMinutes = 35 });
        }

        // Eli's four workout days fall inside the last week, so the 7-day window has four planned workouts.
        var eliPlan = new WorkoutPlan
        {
            TrainerId = tara.Id, ClientId = eli.Id, Title = "Restart plan", Goal = "Get back into a routine", StartDate = Ago(20), EndDate = today.AddDays(40), IsActive = true
        };
        foreach (var offset in new[] { -3, -1, 0, 2 })
        {
            eliPlan.Items.Add(new WorkoutPlanItem { DayOfWeek = today.AddDays(offset).DayOfWeek, ExerciseName = $"Restart workout {offset + 4}", DurationMinutes = 30 });
        }

        var eliDiet = new DietPlan
        {
            TrainerId = tara.Id, ClientId = eli.Id, Title = "Simple eating plan", DailyCalorieTarget = 2400, StartDate = Ago(20), EndDate = today.AddDays(40), IsActive = true,
            Items =
            {
                new DietPlanItem { MealType = MealType.Breakfast, Description = "Eggs on toast", Calories = 500 },
                new DietPlanItem { MealType = MealType.Lunch, Description = "Rice, lentils and salad", Calories = 750 },
                new DietPlanItem { MealType = MealType.Dinner, Description = "Grilled fish and vegetables", Calories = 700 }
            }
        };

        var gusPlan = new WorkoutPlan   // archived: it ended before the account was deactivated
        {
            TrainerId = tara.Id, ClientId = gus.Id, Title = "Spring base plan", StartDate = Ago(90), EndDate = Ago(30), IsActive = false,
            Items = { new WorkoutPlanItem { DayOfWeek = DayOfWeek.Tuesday, ExerciseName = "Rowing machine", DurationMinutes = 30 } }
        };

        var niaPlan = new WorkoutPlan
        {
            TrainerId = sam.Id, ClientId = nia.Id, Title = "Endurance starter", Goal = "Run 5 km", StartDate = Ago(14), EndDate = today.AddDays(45), IsActive = true,
            Items = { new WorkoutPlanItem { DayOfWeek = today.DayOfWeek, ExerciseName = "Easy run", DurationMinutes = 30 } }
        };

        context.WorkoutPlans.AddRange(danaPlan, eliPlan, gusPlan, niaPlan);
        context.DietPlans.Add(eliDiet);
        await context.SaveChangesAsync();

        // ---- logs and measurements (about 90 days) ----
        var logs = new List<WorkoutLog>();
        var meals = new List<MealLog>();
        var measures = new List<HealthMeasurement>();

        // Chris: a workout about every 6 days back to day 88, a weight every week or so, and today's first two meals.
        string[] chrisMoves = ["Squats", "Push-ups", "Treadmill run", "Plank"];
        for (var day = 88; day >= 12; day -= 6)
        {
            logs.Add(new WorkoutLog
            {
                ClientId = chris.Id, ExerciseName = chrisMoves[(day / 6) % chrisMoves.Length], LogDate = Ago(day), DurationMinutes = 30 + day % 20,
                CaloriesBurned = 200 + day % 150, NotesEnc = day % 18 == 4 ? Enc("Steady effort, good form.") : null
            });
        }

        var chrisWeights = new (int Day, decimal Kg)[] { (90, 85.0m), (76, 84.4m), (62, 83.9m), (49, 83.1m), (42, 82.6m), (35, 82.3m), (3, 79.9m), (1, 79.6m) };
        foreach (var (day, kg) in chrisWeights)
        {
            measures.Add(new HealthMeasurement
            {
                ClientId = chris.Id, MeasuredOn = Ago(day), WeightKg = kg, HeightCm = 175m,
                BloodPressureEnc = day % 2 == 0 ? Enc("121/79") : null, HeartRateEnc = day % 2 == 0 ? Enc("68") : null
            });
        }

        var chrisDiet = await context.DietPlanItems.Where(i => i.DietPlan.ClientId == chris.Id && i.DietPlan.IsActive).ToListAsync();
        foreach (var item in chrisDiet.Where(i => i.MealType is MealType.Breakfast or MealType.Lunch))
        {
            meals.Add(new MealLog { ClientId = chris.Id, DietPlanItemId = item.Id, MealType = item.MealType, Description = item.Description, Calories = item.Calories, LogDate = today });
        }

        // Dana: one linked workout on each of the last 7 days (about 100 percent), older unlinked ones, a weight every week.
        for (var back = 0; back <= 6; back++)
        {
            var date = Ago(back);
            logs.Add(new WorkoutLog
            {
                ClientId = dana.Id, WorkoutPlanItemId = danaPlan.Items.Single(i => i.DayOfWeek == date.DayOfWeek).Id, ExerciseName = $"{date.DayOfWeek} session",
                LogDate = date, DurationMinutes = 35, CaloriesBurned = 180 + back * 10
            });
        }

        for (var day = 9; day <= 88; day += 3)
        {
            logs.Add(new WorkoutLog
            {
                ClientId = dana.Id, ExerciseName = day % 2 == 0 ? "Cycling" : "Strength circuit", LogDate = Ago(day), DurationMinutes = 40,
                CaloriesBurned = 250 + day % 120, NotesEnc = day % 12 == 0 ? Enc("Felt great today.") : null
            });
        }

        for (var week = 0; week <= 12; week++)
        {
            measures.Add(new HealthMeasurement
            {
                ClientId = dana.Id, MeasuredOn = Ago(90 - week * 7), WeightKg = 74.0m - week * 0.3m, HeightCm = 168m,
                BloodPressureEnc = week % 2 == 0 ? Enc("116/74") : null, HeartRateEnc = week % 2 == 0 ? Enc("62") : null
            });
        }

        // Eli: one linked workout and two linked meals in the last week (about 12 percent), few measurements.
        logs.Add(new WorkoutLog
        {
            ClientId = eli.Id, WorkoutPlanItemId = eliPlan.Items.First(i => i.DayOfWeek == Ago(3).DayOfWeek).Id, ExerciseName = "Restart workout 1",
            LogDate = Ago(3), DurationMinutes = 30, CaloriesBurned = 210
        });
        foreach (var item in eliDiet.Items.Where(i => i.MealType is MealType.Breakfast or MealType.Lunch))
        {
            meals.Add(new MealLog { ClientId = eli.Id, DietPlanItemId = item.Id, MealType = item.MealType, Description = item.Description, Calories = item.Calories, LogDate = Ago(2) });
        }

        foreach (var (day, kg) in new[] { (45, 92.0m), (20, 91.1m), (4, 90.6m) })
        {
            measures.Add(new HealthMeasurement { ClientId = eli.Id, MeasuredOn = Ago(day), WeightKg = kg, HeightCm = 180m });
        }

        // Uma has no trainer yet: a single measurement. Gus keeps old history after deactivation. Nia is Sam's client.
        measures.Add(new HealthMeasurement { ClientId = uma.Id, MeasuredOn = Ago(10), WeightKg = 63.5m, HeightCm = 165m });
        foreach (var day in new[] { 85, 70, 55, 41 })
        {
            logs.Add(new WorkoutLog { ClientId = gus.Id, ExerciseName = "Rowing machine", LogDate = Ago(day), DurationMinutes = 30, CaloriesBurned = 260 });
            measures.Add(new HealthMeasurement { ClientId = gus.Id, MeasuredOn = Ago(day), WeightKg = 88.0m - (85 - day) * 0.05m, HeightCm = 178m, HeartRateEnc = Enc("70") });
        }

        logs.Add(new WorkoutLog { ClientId = nia.Id, WorkoutPlanItemId = niaPlan.Items.Single().Id, ExerciseName = "Easy run", LogDate = today, DurationMinutes = 30, CaloriesBurned = 300 });
        logs.Add(new WorkoutLog { ClientId = nia.Id, ExerciseName = "Easy run", LogDate = Ago(4), DurationMinutes = 25, CaloriesBurned = 250, NotesEnc = Enc("Light legs.") });
        measures.Add(new HealthMeasurement { ClientId = nia.Id, MeasuredOn = Ago(6), WeightKg = 58.2m, HeightCm = 162m, BloodPressureEnc = Enc("110/70"), HeartRateEnc = Enc("60") });

        context.WorkoutLogs.AddRange(logs);
        context.MealLogs.AddRange(meals);
        context.HealthMeasurements.AddRange(measures);

        // ---- appointments: every status, valid for BR-04 and BR-05 (Approved never overlap; Dana and Eli are back to back) ----
        Appointment Appt(ApplicationUser client, ApplicationUser provider, int dayOffset, int hour, int minute, int minutes, AppointmentStatus status, string reason, string? note = null, int createdDaysAgo = 1)
        {
            var start = utcMidnight.AddDays(dayOffset).AddHours(hour).AddMinutes(minute);
            return new Appointment
            {
                ClientId = client.Id, ProviderId = provider.Id, StartUtc = start, EndUtc = start.AddMinutes(minutes), Status = status,
                ReasonEnc = Enc(reason), ProviderNote = note, CreatedAt = DateTime.UtcNow.AddDays(-createdDaysAgo)
            };
        }

        context.Appointments.AddRange(
            Appt(chris, tara, 1, 9, 0, 60, AppointmentStatus.Approved, "Review my squat form and this week's progress"),
            Appt(dana, tara, 4, 11, 0, 60, AppointmentStatus.Approved, "Plan the next training block"),
            Appt(eli, tara, 4, 12, 0, 30, AppointmentStatus.Approved, "Short check-in after restarting"),
            Appt(chris, tara, 2, 15, 0, 45, AppointmentStatus.Pending, "Talk about adding a rest-day walk"),
            Appt(dana, tara, 3, 10, 0, 30, AppointmentStatus.Pending, "Nutrition questions for the weekend"),
            Appt(eli, tara, 5, 9, 0, 60, AppointmentStatus.Pending, "Help me get back on track"),
            Appt(chris, tara, -10, 10, 0, 60, AppointmentStatus.Rejected, "Extra session before my holiday", "Sorry, I am away that day. Please pick another time.", createdDaysAgo: 12),
            Appt(chris, tara, 6, 16, 0, 60, AppointmentStatus.Cancelled, "Monthly progress review", createdDaysAgo: 3),
            Appt(chris, tara, -14, 10, 0, 60, AppointmentStatus.Completed, "First progress check-in", createdDaysAgo: 20),
            Appt(dana, tara, -21, 9, 0, 30, AppointmentStatus.Completed, "Goal setting", createdDaysAgo: 25),
            Appt(nia, sam, 2, 10, 0, 60, AppointmentStatus.Pending, "Build up to my first 5 km"));

        // ---- feedback from Tara to Chris with matching alerts (the two newest are unread) ----
        var feedback = new (int DaysAgo, string Text, bool Read)[]
        {
            (20, "Great start. Keep your squat depth consistent and add a short warm-up before each session.", true),
            (9, "Your weight is trending down steadily. Keep protein at breakfast and log your meals each day.", false),
            (2, "Good consistency this week. Add one easy walk on rest days and keep logging your workouts.", false)
        };
        foreach (var (daysAgo, text, read) in feedback)
        {
            var when = DateTime.UtcNow.AddDays(-daysAgo);
            context.Feedbacks.Add(new Feedback { TrainerId = tara.Id, ClientId = chris.Id, MessageEnc = Enc(text), CreatedAt = when });
            context.Notifications.Add(new Notification
            {
                UserId = chris.Id, Type = NotificationType.Alert, Message = $"{tara.FullName} left feedback on your progress.", IsRead = read, CreatedAt = when
            });
        }

        await context.SaveChangesAsync();

        // ---- audit rows through the real service (it saves, so it runs last) ----
        var audit = new AuditService(context, TimeProvider.System);
        if (admin is not null)
        {
            foreach (var assigned in new[] { dana, eli, gus })
            {
                await audit.LogAsync(admin.Id, "AdminAssignTrainer", $"Client {assigned.Id}, trainer {tara.Id}");
            }

            await audit.LogAsync(admin.Id, "AdminDeactivateUser", gus.Id);
        }

        await audit.LogAsync(tara.Id, "Login");
        await audit.LogAsync(chris.Id, "Login");
        await audit.Record(tara.Id, chris.Id);
        for (var i = 0; i < feedback.Length; i++)
        {
            await audit.LogAsync(tara.Id, "TrainerSentFeedback", chris.Id);
        }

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
