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
        ["HealthMeasurements"] = await db.HealthMeasurements.CountAsync()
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

    // 3. BR-03 assignment.
    [TestMethod]
    public async Task Seed_CreatesOneTrainerAndOneClient_ClientAssignedToTrainer()
    {
        await SeedAsync();

        var (trainers, clients) = await QueryAsync(async (_, users) =>
            (await users.GetUsersInRoleAsync(AppRoles.Trainer), await users.GetUsersInRoleAsync(AppRoles.Client)));

        Assert.HasCount(1, trainers);
        Assert.HasCount(1, clients);
        Assert.AreEqual(trainers[0].Id, clients[0].TrainerId);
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
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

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
            Assert.IsTrue(workoutLogs.All(l => l.LogDate < today), "Workout logs must be in the past.");
            Assert.IsTrue(workoutLogs.All(l => l.DurationMinutes is >= 1 and <= 600 && l.CaloriesBurned is >= 0 and <= 5000));
            Assert.IsTrue(workoutLogs.Any(l => l.WorkoutPlanItemId != null), "Some workout logs must link to plan items.");
            // REQ-NF-SEC-3.3: seeded notes are ciphertext, not plaintext.
            var enc = _provider!.GetRequiredService<IEncryptionService>();
            Assert.IsTrue(workoutLogs.Any(l => l.NotesEnc != null), "Some workout logs carry notes.");
            Assert.IsTrue(workoutLogs.Where(l => l.NotesEnc != null).All(l =>
                IsBase64(l.NotesEnc!) && !string.IsNullOrWhiteSpace(enc.Decrypt(l.NotesEnc)) && enc.Decrypt(l.NotesEnc) != l.NotesEnc));

            var mealLogs = await db.MealLogs.Where(l => l.ClientId == client.Id).ToListAsync();
            Assert.IsGreaterThanOrEqualTo(3, mealLogs.Count);
            Assert.IsTrue(mealLogs.All(l => l.LogDate < today && l.Calories is >= 0 and <= 5000));
            Assert.IsTrue(mealLogs.Any(l => l.DietPlanItemId != null), "Some meal logs must link to plan items.");

            var measurements = await db.HealthMeasurements.Where(m => m.ClientId == client.Id).ToListAsync();
            Assert.IsGreaterThanOrEqualTo(3, measurements.Count);
            Assert.IsTrue(measurements.All(m => m.MeasuredOn < today
                && m.WeightKg is >= 20m and <= 500m && m.HeightCm is >= 50m and <= 250m));
            Assert.IsTrue(measurements.Any(m => m.BloodPressureEnc != null && m.HeartRateEnc != null), "Some measurements carry BP and HR.");
            Assert.IsTrue(measurements.Where(m => m.BloodPressureEnc != null).All(m =>
                IsBase64(m.BloodPressureEnc!) && IsBase64(m.HeartRateEnc!)
                && Regex.IsMatch(enc.Decrypt(m.BloodPressureEnc)!, @"^\d{2,3}/\d{2,3}$")
                && int.TryParse(enc.Decrypt(m.HeartRateEnc), out _)));

            Assert.AreEqual(0, await db.Appointments.CountAsync(), "Appointments must not be seeded.");
            Assert.AreEqual(0, await db.Feedbacks.CountAsync(), "Feedback must not be seeded.");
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

    // 8. Model and migration snapshot agree.
    [TestMethod]
    public async Task Migrations_AreInSyncWithModel()
    {
        var pending = await QueryAsync((db, _) => Task.FromResult(db.Database.HasPendingModelChanges()));

        Assert.IsFalse(pending, "The model has changes that no migration contains.");
    }
}
