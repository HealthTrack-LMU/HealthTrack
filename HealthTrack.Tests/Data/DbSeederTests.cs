using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Data;

/// <summary>
/// Runs DbSeeder against a throwaway LocalDB database (HealthTrack_Tests_&lt;guid&gt;) built with MigrateAsync,
/// so the real InitialCreate migration is exercised. Inconclusive when LocalDB cannot be reached.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed partial class DbSeederTests
{
    private const string Server = "Server=(localdb)\\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=15";

    // Seed accounts from SRS Section 6 (demo-only credentials), written out independently of the seeder.
    private static readonly (string Email, string Role, string Password)[] Accounts =
    [
        ("admin@healthtrack.local", AppRoles.Administrator, "Admin@12345"),
        ("trainer@healthtrack.local", AppRoles.Trainer, "Trainer@12345"),
        ("client@healthtrack.local", AppRoles.Client, "Client@12345")
    ];

    private ServiceProvider? _provider;
    private string _connectionString = string.Empty;

    [TestInitialize]
    public async Task CreateDatabase()
    {
        try
        {
            await using var probe = new SqlConnection($"{Server};Database=master");
            await probe.OpenAsync();
        }
        catch (SqlException ex)
        {
            Assert.Inconclusive($"SQL Server LocalDB (localdb)\\MSSQLLocalDB is not reachable, so the seeder tests were skipped: {ex.Message}");
        }

        _connectionString = $"{Server};Database=HealthTrack_Tests_{Guid.NewGuid():N}";

        // Mirrors the Identity options in Program.cs.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IEncryptionService>(new EncryptionService(Options.Create(new EncryptionOptions
        {
            Key = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray())
        })));
        services.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(_connectionString), ServiceLifetime.Scoped);
        services.AddIdentity<ApplicationUser, IdentityRole>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 8;
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                options.Lockout.MaxFailedAccessAttempts = 5;
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();
        _provider = services.BuildServiceProvider();

        // A migration failure is a real failure, not an inconclusive result.
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();
    }

    [TestCleanup]
    public async Task DropDatabase()
    {
        if (_provider is null)
        {
            return;
        }

        await using (var scope = _provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureDeletedAsync();
        }

        await _provider.DisposeAsync();
    }

    private static bool IsBase64(string value) => Convert.TryFromBase64String(value, new byte[value.Length], out _);

    private async Task SeedAsync()
    {
        await using var scope = _provider!.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        await DbSeeder.SeedAsync(
            sp.GetRequiredService<ApplicationDbContext>(),
            sp.GetRequiredService<UserManager<ApplicationUser>>(),
            sp.GetRequiredService<RoleManager<IdentityRole>>(),
            sp.GetRequiredService<IEncryptionService>());
    }

    private async Task<T> QueryAsync<T>(Func<ApplicationDbContext, UserManager<ApplicationUser>, Task<T>> query)
    {
        await using var scope = _provider!.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        return await query(sp.GetRequiredService<ApplicationDbContext>(), sp.GetRequiredService<UserManager<ApplicationUser>>());
    }

    private Task<Dictionary<string, int>> CountsAsync() => QueryAsync(async (db, _) => new Dictionary<string, int>
    {
        ["Roles"] = await db.Roles.CountAsync(),
        ["Users"] = await db.Users.CountAsync(),
        ["UserRoles"] = await db.UserRoles.CountAsync(),
        ["WorkoutPlans"] = await db.WorkoutPlans.CountAsync(),
        ["WorkoutPlanItems"] = await db.WorkoutPlanItems.CountAsync(),
        ["DietPlans"] = await db.DietPlans.CountAsync(),
        ["DietPlanItems"] = await db.DietPlanItems.CountAsync(),
        ["WorkoutLogs"] = await db.WorkoutLogs.CountAsync(),
        ["MealLogs"] = await db.MealLogs.CountAsync(),
        ["HealthMeasurements"] = await db.HealthMeasurements.CountAsync(),
        ["Appointments"] = await db.Appointments.CountAsync(),
        ["Feedbacks"] = await db.Feedbacks.CountAsync(),
        ["Notifications"] = await db.Notifications.CountAsync(),
        ["AuditLogs"] = await db.AuditLogs.CountAsync()
    });

    // 1. Key acceptance test.
    [TestMethod]
    public async Task Seed_EmptyDatabase_CreatesThreeRolesAndOneAdministrator()
    {
        await SeedAsync();

        var (roles, admins) = await QueryAsync(async (db, users) =>
            (await db.Roles.Select(r => r.Name!).ToListAsync(), (await users.GetUsersInRoleAsync(AppRoles.Administrator)).Count));

        CollectionAssert.AreEquivalent(new[] { AppRoles.Client, AppRoles.Trainer, AppRoles.Administrator }, roles);
        Assert.AreEqual(1, admins);
    }

    // 2. Idempotent.
    [TestMethod]
    public async Task Seed_RunTwice_ChangesNothingAndDoesNotThrow()
    {
        await SeedAsync();
        var first = await CountsAsync();

        await SeedAsync();
        var second = await CountsAsync();

        CollectionAssert.AreEquivalent(first, second);
        Assert.IsGreaterThan(0, first["Users"], "The first run must have created users.");
    }

    // 3. BR-03 assignment, plus the demo states: a deactivated assigned client, an unassigned client, a second trainer.
    [TestMethod]
    public async Task Seed_CreatesTheDemoTrainersAndClients_WithTheirAssignmentStates()
    {
        await SeedAsync();

        await QueryAsync(async (_, users) =>
        {
            var tara = (await users.FindByEmailAsync("trainer@healthtrack.local"))!;
            var sam = (await users.FindByEmailAsync("sam.trainer@healthtrack.local"))!;
            Assert.IsTrue(await users.IsInRoleAsync(sam, AppRoles.Trainer));
            Assert.IsTrue(sam.IsActive);

            var chris = (await users.FindByEmailAsync("client@healthtrack.local"))!;
            var dana = (await users.FindByEmailAsync("dana.client@healthtrack.local"))!;
            var eli = (await users.FindByEmailAsync("eli.client@healthtrack.local"))!;
            var gus = (await users.FindByEmailAsync("gus.client@healthtrack.local"))!;
            var uma = (await users.FindByEmailAsync("uma.client@healthtrack.local"))!;
            var nia = (await users.FindByEmailAsync("nia.client@healthtrack.local"))!;

            foreach (var assigned in new[] { chris, dana, eli, gus })
                Assert.AreEqual(tara.Id, assigned.TrainerId, $"{assigned.Email} must be assigned to Tara.");
            Assert.IsFalse(gus.IsActive, "Gus is the deactivated assigned client (BR-09).");
            foreach (var active in new[] { chris, dana, eli, uma, nia })
                Assert.IsTrue(active.IsActive, active.Email);
            Assert.IsNull(uma.TrainerId, "Uma is the active, unassigned client.");
            Assert.AreEqual(sam.Id, nia.TrainerId, "Nia belongs to the second trainer (BR-03 isolation).");

            foreach (var client in new[] { chris, dana, eli, gus, uma, nia })
                Assert.IsTrue(await users.IsInRoleAsync(client, AppRoles.Client), client.Email);
            return 0;
        });
    }

    // The new demo accounts use the existing role passwords (documented in the README for the three original accounts).
    [TestMethod]
    public async Task Seed_DemoAccounts_HaveWorkingPasswordsAndRequiredFields()
    {
        await SeedAsync();

        foreach (var (email, role, password) in new[]
        {
            ("dana.client@healthtrack.local", AppRoles.Client, "Client@12345"), ("eli.client@healthtrack.local", AppRoles.Client, "Client@12345"),
            ("uma.client@healthtrack.local", AppRoles.Client, "Client@12345"), ("gus.client@healthtrack.local", AppRoles.Client, "Client@12345"),
            ("nia.client@healthtrack.local", AppRoles.Client, "Client@12345"), ("sam.trainer@healthtrack.local", AppRoles.Trainer, "Trainer@12345")
        })
        {
            await QueryAsync(async (_, users) =>
            {
                var user = await users.FindByEmailAsync(email);
                Assert.IsNotNull(user, $"{email} was not seeded.");
                Assert.IsTrue(await users.CheckPasswordAsync(user, password), $"{email}: password does not verify.");
                Assert.IsTrue(await users.IsInRoleAsync(user, role), $"{email}: role.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(user.FullName));
                Assert.IsFalse(string.IsNullOrWhiteSpace(user.Gender));
                Assert.IsGreaterThanOrEqualTo(50m, user.HeightCm);
                Assert.IsLessThanOrEqualTo(250m, user.HeightCm);
                Assert.AreNotEqual(default, user.PrivacyConsentAt);
                if (role == AppRoles.Trainer) Assert.IsFalse(string.IsNullOrWhiteSpace(user.Specialty), "A trainer needs a specialty.");
                return 0;
            });
        }
    }

    // 4. Accounts: password, role, active, required fields.
    [TestMethod]
    public async Task Seed_Accounts_HaveWorkingPasswordsRolesAndRequiredFields()
    {
        await SeedAsync();

        foreach (var (email, role, password) in Accounts)
        {
            await QueryAsync(async (_, users) =>
            {
                var user = await users.FindByEmailAsync(email);
                Assert.IsNotNull(user, $"{email} was not seeded.");

                Assert.IsTrue(await users.CheckPasswordAsync(user, password), $"{email}: password does not verify.");
                Assert.IsTrue(await users.IsInRoleAsync(user, role), $"{email}: not in role {role}.");
                Assert.IsTrue(user.IsActive, $"{email}: must be active.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(user.FullName), $"{email}: FullName.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(user.Gender), $"{email}: Gender.");
                Assert.IsGreaterThanOrEqualTo(50m, user.HeightCm, $"{email}: HeightCm.");
                Assert.IsLessThanOrEqualTo(250m, user.HeightCm, $"{email}: HeightCm.");
                Assert.IsLessThan(DateOnly.FromDateTime(DateTime.UtcNow), user.DateOfBirth, $"{email}: DateOfBirth must be in the past.");
                Assert.AreNotEqual(default, user.PrivacyConsentAt, $"{email}: PrivacyConsentAt.");
                return 0;
            });
        }

        var trainer = await QueryAsync((_, users) => users.FindByEmailAsync("trainer@healthtrack.local"));
        Assert.AreEqual("Strength and conditioning", trainer!.Specialty);
    }

    // 5. REQ-FUNC-1.1 password policy, independent of the Identity options.
    [TestMethod]
    public void SeedPasswords_SatisfyRegistrationPolicy()
    {
        foreach (var (email, _, password) in Accounts)
        {
            Assert.IsGreaterThanOrEqualTo(8, password.Length, $"{email}: length.");
            Assert.IsTrue(UpperCase().IsMatch(password), $"{email}: upper case.");
            Assert.IsTrue(LowerCase().IsMatch(password), $"{email}: lower case.");
            Assert.IsTrue(Digit().IsMatch(password), $"{email}: digit.");
            Assert.IsTrue(Symbol().IsMatch(password), $"{email}: symbol.");
        }
    }

    [GeneratedRegex("[A-Z]")] private static partial Regex UpperCase();
    [GeneratedRegex("[a-z]")] private static partial Regex LowerCase();
    [GeneratedRegex("[0-9]")] private static partial Regex Digit();
    [GeneratedRegex("[^A-Za-z0-9]")] private static partial Regex Symbol();

    // 6. Sample data for the client.
    [TestMethod]
    public async Task Seed_SampleData_BelongsToClientAndFollowsRules()
    {
        await SeedAsync();
        var today = DateOnly.FromDateTime(DateTime.Today);   // the app reads the local date

        await QueryAsync(async (db, users) =>
        {
            var trainer = (await users.FindByEmailAsync("trainer@healthtrack.local"))!;
            var client = (await users.FindByEmailAsync("client@healthtrack.local"))!;

            var workoutPlan = await db.WorkoutPlans.Include(p => p.Items).SingleAsync(p => p.ClientId == client.Id);
            Assert.IsTrue(workoutPlan.IsActive);
            Assert.AreEqual(trainer.Id, workoutPlan.TrainerId);
            Assert.IsGreaterThanOrEqualTo(3, workoutPlan.Items.Count, "Workout plan needs several items.");
            Assert.IsTrue(workoutPlan.StartDate <= today && today <= workoutPlan.EndDate, "Workout plan must span today.");

            var dietPlan = await db.DietPlans.Include(p => p.Items).SingleAsync(p => p.ClientId == client.Id);
            Assert.IsTrue(dietPlan.IsActive);
            Assert.AreEqual(trainer.Id, dietPlan.TrainerId);
            Assert.IsGreaterThanOrEqualTo(3, dietPlan.Items.Count, "Diet plan needs several items.");
            Assert.IsTrue(dietPlan.StartDate <= today && today <= dietPlan.EndDate, "Diet plan must span today.");

            var workoutLogs = await db.WorkoutLogs.Where(l => l.ClientId == client.Id).ToListAsync();
            Assert.IsGreaterThanOrEqualTo(3, workoutLogs.Count);
            Assert.IsTrue(workoutLogs.All(l => l.LogDate <= today), "Workout logs must not be in the future.");
            Assert.IsTrue(workoutLogs.All(l => l.DurationMinutes is >= 1 and <= 600 && l.CaloriesBurned is >= 0 and <= 5000));
            Assert.IsTrue(workoutLogs.Any(l => l.WorkoutPlanItemId != null), "Some workout logs must link to plan items.");
            // REQ-NF-SEC-3.3: seeded notes are ciphertext, not plaintext.
            var enc = _provider!.GetRequiredService<IEncryptionService>();
            Assert.IsTrue(workoutLogs.Any(l => l.NotesEnc != null), "Some workout logs carry notes.");
            Assert.IsTrue(workoutLogs.Where(l => l.NotesEnc != null).All(l =>
                IsBase64(l.NotesEnc!) && !string.IsNullOrWhiteSpace(enc.Decrypt(l.NotesEnc)) && enc.Decrypt(l.NotesEnc) != l.NotesEnc));

            var mealLogs = await db.MealLogs.Where(l => l.ClientId == client.Id).ToListAsync();
            Assert.IsGreaterThanOrEqualTo(3, mealLogs.Count);
            Assert.IsTrue(mealLogs.All(l => l.LogDate <= today && l.Calories is >= 0 and <= 5000));
            Assert.IsTrue(mealLogs.Any(l => l.DietPlanItemId != null), "Some meal logs must link to plan items.");

            var measurements = await db.HealthMeasurements.Where(m => m.ClientId == client.Id).ToListAsync();
            Assert.IsGreaterThanOrEqualTo(3, measurements.Count);
            Assert.IsTrue(measurements.All(m => m.MeasuredOn <= today
                && m.WeightKg is >= 20m and <= 500m && m.HeightCm is >= 50m and <= 250m));
            Assert.IsTrue(measurements.Any(m => m.BloodPressureEnc != null && m.HeartRateEnc != null), "Some measurements carry BP and HR.");
            Assert.IsTrue(measurements.Where(m => m.BloodPressureEnc != null).All(m =>
                IsBase64(m.BloodPressureEnc!) && IsBase64(m.HeartRateEnc!)
                && Regex.IsMatch(enc.Decrypt(m.BloodPressureEnc)!, @"^\d{2,3}/\d{2,3}$")
                && int.TryParse(enc.Decrypt(m.HeartRateEnc), out _)));
            return 0;
        });
    }

    // 7. Everything seeded is valid.
    [TestMethod]
    public async Task Seed_AllEntities_PassValidation()
    {
        await SeedAsync();

        await QueryAsync(async (db, _) =>
        {
            var entities = new List<object>();
            entities.AddRange(await db.Users.ToListAsync());
            entities.AddRange(await db.WorkoutPlans.ToListAsync());
            entities.AddRange(await db.WorkoutPlanItems.ToListAsync());
            entities.AddRange(await db.DietPlans.ToListAsync());
            entities.AddRange(await db.DietPlanItems.ToListAsync());
            entities.AddRange(await db.WorkoutLogs.ToListAsync());
            entities.AddRange(await db.MealLogs.ToListAsync());
            entities.AddRange(await db.HealthMeasurements.ToListAsync());
            entities.AddRange(await db.Appointments.ToListAsync());
            entities.AddRange(await db.Feedbacks.ToListAsync());
            entities.AddRange(await db.Notifications.ToListAsync());
            entities.AddRange(await db.AuditLogs.ToListAsync());
            Assert.IsNotEmpty(entities, "Nothing was seeded.");

            foreach (var entity in entities)
            {
                var results = new List<ValidationResult>();
                var ok = Validator.TryValidateObject(entity, new ValidationContext(entity), results, validateAllProperties: true);
                Assert.IsTrue(ok, $"{entity.GetType().Name} failed validation: {string.Join("; ", results.Select(r => r.ErrorMessage))}");
            }

            return 0;
        });
    }

    // ---- the viva demo states (every dashboard has something to show) ----

    private static readonly DateOnly LocalToday = DateOnly.FromDateTime(DateTime.Today);

    [TestMethod]
    public async Task Seed_ClientsShowMixedAdherence_AHighOneAndALowOne()
    {
        await SeedAsync();

        await QueryAsync(async (db, users) =>
        {
            var progress = new ProgressService(db, TimeProvider.System);
            var dana = (await users.FindByEmailAsync("dana.client@healthtrack.local"))!;
            var eli = (await users.FindByEmailAsync("eli.client@healthtrack.local"))!;
            var chris = (await users.FindByEmailAsync("client@healthtrack.local"))!;

            var danaAdherence = await progress.GetAdherenceAsync(dana.Id, LocalToday.AddDays(-6), LocalToday);
            var eliAdherence = await progress.GetAdherenceAsync(eli.Id, LocalToday.AddDays(-6), LocalToday);
            var chrisAdherence = await progress.GetAdherenceAsync(chris.Id, LocalToday.AddDays(-6), LocalToday);

            Assert.IsGreaterThanOrEqualTo(90, danaAdherence.Percentage ?? 0, "Dana is the near-100 percent client.");
            Assert.IsNotNull(eliAdherence.Percentage, "Eli has a plan, so a percentage.");
            Assert.IsLessThan(50, eliAdherence.Percentage!.Value, "Eli is the low (at risk) client.");
            Assert.IsNotNull(chrisAdherence.Percentage);
            return 0;
        });
    }

    [TestMethod]
    public async Task Seed_ChrisHasTodaysMealLogs_SomePlanItemsStayUndone_AndHistorySpans90Days()
    {
        await SeedAsync();

        await QueryAsync(async (db, users) =>
        {
            var chris = (await users.FindByEmailAsync("client@healthtrack.local"))!;
            var todays = await db.MealLogs.Where(m => m.ClientId == chris.Id && m.LogDate == LocalToday).ToListAsync();
            var planItems = await db.DietPlanItems.CountAsync(i => i.DietPlan.ClientId == chris.Id && i.DietPlan.IsActive);

            Assert.IsGreaterThanOrEqualTo(2, todays.Count, "Today's meal logs are needed for the tiles.");
            Assert.IsTrue(todays.All(m => m.DietPlanItemId != null), "Today's meals are linked to the plan.");
            Assert.IsLessThan(planItems, todays.Select(m => m.DietPlanItemId).Distinct().Count(), "Some meals must stay unlogged so Log buttons show.");

            foreach (var email in new[] { "client@healthtrack.local", "dana.client@healthtrack.local" })
            {
                var id = (await users.FindByEmailAsync(email))!.Id;
                Assert.IsLessThanOrEqualTo(LocalToday.AddDays(-85), await db.WorkoutLogs.Where(l => l.ClientId == id).MinAsync(l => l.LogDate), $"{email}: workouts must reach back about 90 days.");
                Assert.IsLessThanOrEqualTo(LocalToday.AddDays(-85), await db.HealthMeasurements.Where(m => m.ClientId == id).MinAsync(m => m.MeasuredOn), $"{email}: measurements must reach back about 90 days.");
                Assert.IsGreaterThanOrEqualTo(8, await db.HealthMeasurements.CountAsync(m => m.ClientId == id), $"{email}: enough points for the weight chart.");
            }

            return 0;
        });
    }

    [TestMethod]
    public async Task Seed_AppointmentsCoverEveryStatus_FollowBr04AndBr05_AndAreEncrypted()
    {
        await SeedAsync();
        var now = DateTime.UtcNow;

        await QueryAsync(async (db, _) =>
        {
            var all = await db.Appointments.AsNoTracking().ToListAsync();
            var enc = _provider!.GetRequiredService<IEncryptionService>();

            CollectionAssert.IsSubsetOf(Enum.GetValues<AppointmentStatus>().ToList(), all.Select(a => a.Status).Distinct().ToList());

            // BR-05 end states are reachable from their allowed predecessors; a Completed one has already started (D2).
            Assert.IsTrue(all.Where(a => a.Status == AppointmentStatus.Completed).All(a => a.StartUtc < now), "Completed appointments are in the past.");
            Assert.IsTrue(all.Where(a => a.Status is AppointmentStatus.Pending or AppointmentStatus.Approved).All(a => a.EndUtc > now), "Open appointments are in the future.");
            Assert.IsTrue(all.All(a => a.EndUtc > a.StartUtc && (a.EndUtc - a.StartUtc).TotalMinutes is 30 or 45 or 60));

            // BR-04: no two Approved appointments of one provider overlap; back-to-back is allowed.
            var approved = all.Where(a => a.Status == AppointmentStatus.Approved).ToList();
            foreach (var a in approved)
            {
                foreach (var b in approved.Where(b => b.Id > a.Id && b.ProviderId == a.ProviderId))
                {
                    Assert.IsFalse(a.StartUtc < b.EndUtc && a.EndUtc > b.StartUtc, $"Approved appointments {a.Id} and {b.Id} overlap.");
                }
            }

            Assert.IsTrue(approved.Any(a => approved.Any(b => b.ProviderId == a.ProviderId && b.StartUtc == a.EndUtc)), "A back-to-back pair shows BR-04 allows it.");
            Assert.IsTrue(all.All(a => IsBase64(a.ReasonEnc) && !string.IsNullOrWhiteSpace(enc.Decrypt(a.ReasonEnc))), "Reasons are stored encrypted.");
            return 0;
        });
    }

    [TestMethod]
    public async Task Seed_FeedbackFromTaraToChris_IsEncrypted_WithMatchingUnreadAlerts_AndAuditRows()
    {
        await SeedAsync();

        await QueryAsync(async (db, users) =>
        {
            var tara = (await users.FindByEmailAsync("trainer@healthtrack.local"))!;
            var chris = (await users.FindByEmailAsync("client@healthtrack.local"))!;
            var enc = _provider!.GetRequiredService<IEncryptionService>();

            var feedback = await db.Feedbacks.AsNoTracking().Where(f => f.ClientId == chris.Id).ToListAsync();
            Assert.IsGreaterThanOrEqualTo(2, feedback.Count);
            Assert.IsLessThanOrEqualTo(3, feedback.Count);
            Assert.IsTrue(feedback.All(f => f.TrainerId == tara.Id && IsBase64(f.MessageEnc)));
            var texts = feedback.Select(f => enc.Decrypt(f.MessageEnc)!).ToList();
            Assert.IsTrue(texts.All(x => !string.IsNullOrWhiteSpace(x)));

            var alerts = await db.Notifications.AsNoTracking()
                .Where(n => n.UserId == chris.Id && n.Type == NotificationType.Alert && n.Message.Contains("left feedback")).ToListAsync();
            Assert.IsGreaterThanOrEqualTo(2, alerts.Count(a => !a.IsRead), "The newest feedback has unread alerts.");
            Assert.IsTrue(alerts.All(a => a.ReminderKey is null && texts.All(x => !a.Message.Contains(x))), "Alerts carry no feedback text.");

            var audit = await db.AuditLogs.AsNoTracking().ToListAsync();
            Assert.IsTrue(audit.Any(a => a.Action == "TrainerViewedClient" && a.UserId == tara.Id && a.Detail == chris.Id));
            Assert.IsTrue(audit.Any(a => a.Action == "TrainerSentFeedback" && a.UserId == tara.Id && a.Detail == chris.Id));
            Assert.IsTrue(audit.All(a => a.Detail is null || texts.All(x => !a.Detail.Contains(x))), "Audit details never hold a message body.");
            return 0;
        });
    }

    [TestMethod]
    public async Task Seed_EveryEncryptedColumn_IsCiphertextThatDecrypts()
    {
        await SeedAsync();

        await QueryAsync(async (db, _) =>
        {
            var enc = _provider!.GetRequiredService<IEncryptionService>();
            var stored = (await db.WorkoutLogs.Where(l => l.NotesEnc != null).Select(l => l.NotesEnc!).ToListAsync())
                .Concat(await db.HealthMeasurements.Where(m => m.BloodPressureEnc != null).Select(m => m.BloodPressureEnc!).ToListAsync())
                .Concat(await db.HealthMeasurements.Where(m => m.HeartRateEnc != null).Select(m => m.HeartRateEnc!).ToListAsync())
                .Concat(await db.Appointments.Select(a => a.ReasonEnc).ToListAsync())
                .Concat(await db.Feedbacks.Select(f => f.MessageEnc).ToListAsync())
                .ToList();

            Assert.IsNotEmpty(stored);
            foreach (var value in stored)
            {
                Assert.IsTrue(IsBase64(value), "Not Base64 ciphertext.");
                Assert.AreNotEqual(value, enc.Decrypt(value));
            }

            return 0;
        });
    }

    // A database seeded by the older seed (Chris only) must receive the extras once, and a repeat run must change nothing.
    [TestMethod]
    public async Task Seed_ADatabaseSeededByTheOldSeed_GetsTheDemoExtrasOnce()
    {
        await SeedAsync();
        await QueryAsync(async (db, _) =>
        {
            var extraEmails = new[] { "dana.client@healthtrack.local", "eli.client@healthtrack.local", "uma.client@healthtrack.local",
                                      "gus.client@healthtrack.local", "nia.client@healthtrack.local", "sam.trainer@healthtrack.local" };
            var ids = await db.Users.Where(u => extraEmails.Contains(u.Email!)).Select(u => u.Id).ToListAsync();
            await db.Feedbacks.ExecuteDeleteAsync();
            await db.Appointments.ExecuteDeleteAsync();
            await db.Notifications.ExecuteDeleteAsync();
            await db.AuditLogs.ExecuteDeleteAsync();
            await db.WorkoutLogs.Where(l => ids.Contains(l.ClientId)).ExecuteDeleteAsync();
            await db.MealLogs.Where(l => ids.Contains(l.ClientId)).ExecuteDeleteAsync();
            await db.HealthMeasurements.Where(l => ids.Contains(l.ClientId)).ExecuteDeleteAsync();
            await db.WorkoutPlanItems.Where(i => ids.Contains(i.WorkoutPlan.ClientId)).ExecuteDeleteAsync();
            await db.WorkoutPlans.Where(p => ids.Contains(p.ClientId)).ExecuteDeleteAsync();
            await db.DietPlanItems.Where(i => ids.Contains(i.DietPlan.ClientId)).ExecuteDeleteAsync();
            await db.DietPlans.Where(p => ids.Contains(p.ClientId)).ExecuteDeleteAsync();
            await db.Users.Where(u => ids.Contains(u.Id)).ExecuteDeleteAsync();
            return 0;
        });

        await SeedAsync();
        var afterRepair = await CountsAsync();
        await SeedAsync();
        var again = await CountsAsync();

        Assert.IsGreaterThan(0, afterRepair["Feedbacks"]);
        CollectionAssert.AreEquivalent(afterRepair, again);
    }

    // 8. Model and migration snapshot agree.
    [TestMethod]
    public async Task Migrations_AreInSyncWithModel()
    {
        var pending = await QueryAsync((db, _) => Task.FromResult(db.Database.HasPendingModelChanges()));

        Assert.IsFalse(pending, "The model has changes that no migration contains.");
    }
}
