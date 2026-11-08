using System.Security.Claims;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Services;

/// <summary>
/// ReportService against a throwaway LocalDB database (HealthTrack_Tests_&lt;guid&gt;). Today is Wednesday 2026-11-04 and the
/// default period is Monday 2026-10-26 to 2026-11-04. Inconclusive when LocalDB cannot be reached.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class ReportServiceQueryTests
{
    private const string Server = "Server=(localdb)\\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=15";
    private static readonly DateOnly Today = new(2026, 11, 4);
    private static readonly DateOnly From = new(2026, 10, 26);

    private string _connectionString = string.Empty;
    private bool _created;
    private string _trainer1 = string.Empty;
    private string _trainer2 = string.Empty;
    private string _admin = string.Empty;
    private string _alice = string.Empty;   // Client of trainer 1
    private string _bob = string.Empty;     // Client of trainer 1
    private string _xavi = string.Empty;    // Client of trainer 2
    private string _loner = string.Empty;   // Client with no trainer

    [TestInitialize]
    public void CreateDatabase()
    {
        try
        {
            using var probe = new SqlConnection($"{Server};Database=master");
            probe.Open();
        }
        catch (SqlException ex)
        {
            Assert.Inconclusive($"SQL Server LocalDB (localdb)\\MSSQLLocalDB is not reachable, so the database tests were skipped: {ex.Message}");
        }

        _connectionString = $"{Server};Database=HealthTrack_Tests_{Guid.NewGuid():N}";
        _created = true;
        using var db = NewContext();
        db.Database.EnsureCreated();

        _trainer1 = AddUser(db, "Alpha Trainer", AppRoles.Trainer);
        _trainer2 = AddUser(db, "Beta Trainer", AppRoles.Trainer);
        _admin = AddUser(db, "Root Admin", AppRoles.Administrator);
        _alice = AddUser(db, "Alice Client", AppRoles.Client, _trainer1);
        _bob = AddUser(db, "Bob Client", AppRoles.Client, _trainer1);
        _xavi = AddUser(db, "Xavi Client", AppRoles.Client, _trainer2);
        _loner = AddUser(db, "Loner Client", AppRoles.Client);
    }

    [TestCleanup]
    public void DropDatabase()
    {
        if (_created)
        {
            using var db = NewContext();
            db.Database.EnsureDeleted();
        }
    }

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(_connectionString).Options);

    private static string AddUser(ApplicationDbContext db, string fullName, string role, string? trainerId = null, bool active = true)
    {
        var user = ValidUser();
        var key = fullName.Replace(' ', '.').ToLowerInvariant();
        user.UserName = key;
        user.Email = $"{key}@example.com";
        user.FullName = fullName;
        user.TrainerId = trainerId;
        user.IsActive = active;
        db.Users.Add(user);
        var roleRow = db.Roles.FirstOrDefault(r => r.Name == role)
                      ?? db.Roles.Add(new IdentityRole { Name = role, NormalizedName = role.ToUpperInvariant() }).Entity;
        db.SaveChanges();
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = roleRow.Id });
        db.SaveChanges();
        return user.Id;
    }

    // A ReportService for the given caller (null = anonymous), the way the app builds it per request.
    private ReportService ServiceFor(ApplicationDbContext db, string? userId, string? role)
    {
        var http = new DefaultHttpContext();
        if (userId is not null && role is not null)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Role, role)], "Test"));
        }

        var scope = new AccessScopeService(new HttpContextAccessor { HttpContext = http }, db);
        return new ReportService(db, ProgressFor(db), scope, new FixedTimeProvider(new DateTimeOffset(Today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero)));
    }

    private static ProgressService ProgressFor(ApplicationDbContext db) =>
        new(db, new FixedTimeProvider(new DateTimeOffset(Today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero)));

    private void Seed(params object[] entities)
    {
        using var db = NewContext();
        db.AddRange(entities);
        db.SaveChanges();
    }

    private static WorkoutLog Workout(string clientId, DateOnly date, int calories = 100, string exercise = "Run", int? itemId = null) =>
        new() { ClientId = clientId, ExerciseName = exercise, LogDate = date, DurationMinutes = 30, CaloriesBurned = calories, WorkoutPlanItemId = itemId };

    private static MealLog Meal(string clientId, DateOnly date) =>
        new() { ClientId = clientId, MealType = MealType.Lunch, Description = "Meal", LogDate = date, Calories = 500 };

    private static HealthMeasurement Measurement(string clientId, DateOnly date, decimal weight) =>
        new() { ClientId = clientId, MeasuredOn = date, WeightKg = weight, HeightCm = 175m };

    private WorkoutPlan WorkoutPlanFor(string clientId, DateOnly start, DateOnly end, params DayOfWeek[] days)
    {
        var plan = new WorkoutPlan { TrainerId = _trainer1, ClientId = clientId, Title = "Plan", StartDate = start, EndDate = end };
        foreach (var day in days)
        {
            plan.Items.Add(new WorkoutPlanItem { DayOfWeek = day, ExerciseName = "Run" });
        }

        return plan;
    }

    private DietPlan DietPlanFor(string clientId, DateOnly start, DateOnly end) =>
        new() { TrainerId = _trainer1, ClientId = clientId, Title = "Diet", DailyCalorieTarget = 2000, StartDate = start, EndDate = end };

    private static AuditLog Login(string userId, DateTime utc, string action = "Login") =>
        new() { UserId = userId, Action = action, CreatedAt = DateTime.SpecifyKind(utc, DateTimeKind.Utc) };

    // ---------- Client performance (B1) ----------

    [TestMethod]
    public async Task GetClientPerformance_ListsOnlyTheTrainersAssignedClients_WithTheirFiguresForThePeriod()
    {
        Seed(Workout(_alice, new DateOnly(2026, 10, 27), 200), Workout(_alice, new DateOnly(2026, 11, 3), 300), Workout(_alice, new DateOnly(2026, 10, 1), 999),
            Workout(_bob, new DateOnly(2026, 11, 2), 150), Workout(_xavi, new DateOnly(2026, 11, 2), 400), Workout(_loner, new DateOnly(2026, 11, 2), 400),
            Measurement(_alice, new DateOnly(2026, 10, 27), 80.0m), Measurement(_alice, new DateOnly(2026, 11, 3), 79.2m), Measurement(_alice, new DateOnly(2026, 10, 1), 95m));
        using var db = NewContext();

        var rows = await ServiceFor(db, _trainer1, AppRoles.Trainer).GetClientPerformanceAsync(From, Today);

        CollectionAssert.AreEqual(new[] { "Alice Client", "Bob Client" }, rows.Select(r => r.ClientName).ToArray());
        Assert.AreEqual(2, rows[0].WorkoutsCount);
        Assert.AreEqual(500, rows[0].CaloriesBurned);
        Assert.AreEqual(-0.8m, rows[0].WeightChangeKg);
        Assert.AreEqual("-0.8 kg", rows[0].WeightChangeDisplay);
        Assert.AreEqual(1, rows[1].WorkoutsCount);
        Assert.AreEqual(150, rows[1].CaloriesBurned);
    }

    [TestMethod]
    public async Task GetClientPerformance_DeactivatedAssignedClient_IsStillListed()
    {
        using (var db = NewContext())
        {
            AddUser(db, "Dormant Client", AppRoles.Client, _trainer1, active: false);
        }

        using var read = NewContext();
        var rows = await ServiceFor(read, _trainer1, AppRoles.Trainer).GetClientPerformanceAsync(From, Today);

        var dormant = rows.Single(r => r.ClientName == "Dormant Client");
        Assert.IsFalse(dormant.IsActive);
    }

    [TestMethod]
    public async Task GetClientPerformance_WeightChange_IsLastMinusFirst_AndNullWithFewerThanTwoMeasurements()
    {
        Seed(Measurement(_alice, new DateOnly(2026, 11, 3), 81.0m), Measurement(_alice, new DateOnly(2026, 10, 27), 80.0m), Measurement(_alice, new DateOnly(2026, 10, 30), 90.0m),
            Measurement(_bob, new DateOnly(2026, 11, 1), 70m));
        using var db = NewContext();

        var rows = await ServiceFor(db, _trainer1, AppRoles.Trainer).GetClientPerformanceAsync(From, Today);

        Assert.AreEqual(1.0m, rows.Single(r => r.ClientName == "Alice Client").WeightChangeKg);
        Assert.AreEqual("+1.0 kg", rows.Single(r => r.ClientName == "Alice Client").WeightChangeDisplay);
        var bob = rows.Single(r => r.ClientName == "Bob Client");
        Assert.IsNull(bob.WeightChangeKg);
        Assert.AreEqual("n/a", bob.WeightChangeDisplay);
    }

    [TestMethod]
    public async Task GetClientPerformance_Adherence_EqualsProgressServiceAndNoPlanIsNull()
    {
        var plan = WorkoutPlanFor(_alice, From, new DateOnly(2026, 11, 30), DayOfWeek.Monday, DayOfWeek.Wednesday);
        Seed(plan);
        Seed(Workout(_alice, new DateOnly(2026, 10, 26), itemId: plan.Items.First(i => i.DayOfWeek == DayOfWeek.Monday).Id));
        using var db = NewContext();

        var rows = await ServiceFor(db, _trainer1, AppRoles.Trainer).GetClientPerformanceAsync(From, Today);

        var expected = await ProgressFor(db).GetAdherenceAsync(_alice, From, Today);
        var alice = rows.Single(r => r.ClientName == "Alice Client");
        Assert.AreEqual(expected.Display, alice.AdherenceDisplay);
        Assert.AreEqual(expected.Percentage, alice.AdherencePercentage);
        Assert.AreEqual("25%", alice.AdherenceDisplay);
        var bob = rows.Single(r => r.ClientName == "Bob Client");
        Assert.AreEqual("No plan", bob.AdherenceDisplay);
        Assert.IsNull(bob.AdherencePercentage);
    }

    [TestMethod]
    public async Task GetClientPerformance_AdministratorClientAndAnonymous_GetNothing()
    {
        Seed(Workout(_alice, new DateOnly(2026, 11, 3)));
        using var db = NewContext();

        Assert.IsEmpty(await ServiceFor(db, _admin, AppRoles.Administrator).GetClientPerformanceAsync(From, Today));
        Assert.IsEmpty(await ServiceFor(db, _alice, AppRoles.Client).GetClientPerformanceAsync(From, Today));
        Assert.IsEmpty(await ServiceFor(db, null, null).GetClientPerformanceAsync(From, Today));
    }

    // ---------- Popular routines (B2) ----------

    [TestMethod]
    public async Task GetPopularRoutines_RanksByCount_ThenByName_AndHonoursThePeriod()
    {
        var day = new DateOnly(2026, 11, 2);
        Seed(Enumerable.Repeat(0, 5).Select(_ => (object)Workout(_alice, day, exercise: "Squat")).Concat(
            Enumerable.Repeat(0, 2).Select(_ => (object)Workout(_bob, day, exercise: "Lunge"))).Concat(
            Enumerable.Repeat(0, 2).Select(_ => (object)Workout(_bob, day, exercise: "Burpee"))).Concat(
            Enumerable.Repeat(0, 9).Select(_ => (object)Workout(_bob, new DateOnly(2026, 9, 1), exercise: "Row"))).ToArray());
        using var db = NewContext();

        var report = await ServiceFor(db, _trainer1, AppRoles.Trainer).GetPopularRoutinesAsync(From, Today);

        CollectionAssert.AreEqual(new[] { "Squat", "Burpee", "Lunge" }, report.Exercises.Select(e => e.ExerciseName).ToArray());
        Assert.AreEqual(5, report.Exercises[0].Count);
    }

    [TestMethod]
    public async Task GetPopularRoutines_ReturnsAtMostTenExercises()
    {
        Seed(Enumerable.Range(1, 12).Select(i => (object)Workout(_alice, new DateOnly(2026, 11, 2), exercise: $"Move {i:00}")).ToArray());
        using var db = NewContext();

        var report = await ServiceFor(db, _trainer1, AppRoles.Trainer).GetPopularRoutinesAsync(From, Today);

        Assert.HasCount(10, report.Exercises);
    }

    [TestMethod]
    public async Task GetPopularRoutines_TrainerCountsOnlyAssignedClients_AdministratorCountsAll_OthersGetNothing()
    {
        var day = new DateOnly(2026, 11, 2);
        Seed(Workout(_alice, day, exercise: "Lunge"), Workout(_xavi, day, exercise: "Squat"), Workout(_loner, day, exercise: "Squat"));
        using var db = NewContext();

        var trainer = await ServiceFor(db, _trainer1, AppRoles.Trainer).GetPopularRoutinesAsync(From, Today);
        var admin = await ServiceFor(db, _admin, AppRoles.Administrator).GetPopularRoutinesAsync(From, Today);

        CollectionAssert.AreEqual(new[] { "Lunge" }, trainer.Exercises.Select(e => e.ExerciseName).ToArray());
        CollectionAssert.AreEqual(new[] { "Squat", "Lunge" }, admin.Exercises.Select(e => e.ExerciseName).ToArray());
        Assert.AreEqual(2, admin.Exercises[0].Count);
        foreach (var report in new[] { await ServiceFor(db, _alice, AppRoles.Client).GetPopularRoutinesAsync(From, Today), await ServiceFor(db, null, null).GetPopularRoutinesAsync(From, Today) })
        {
            Assert.IsEmpty(report.Exercises);
            Assert.IsEmpty(report.PlanTypes);
        }
    }

    [TestMethod]
    public async Task GetPopularRoutines_PlanTypes_CountPlansOverlappingThePeriod_ScopedLikeTheExercises()
    {
        Seed(WorkoutPlanFor(_alice, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 30)), WorkoutPlanFor(_bob, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 20)),
            WorkoutPlanFor(_alice, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30)), DietPlanFor(_alice, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 30)),
            WorkoutPlanFor(_xavi, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 30)), DietPlanFor(_xavi, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 30)));
        using var db = NewContext();

        var trainer = await ServiceFor(db, _trainer1, AppRoles.Trainer).GetPopularRoutinesAsync(From, Today);
        var admin = await ServiceFor(db, _admin, AppRoles.Administrator).GetPopularRoutinesAsync(From, Today);

        CollectionAssert.AreEqual(new[] { "Workout:2", "Diet:1" }, trainer.PlanTypes.Select(p => $"{p.PlanType}:{p.Count}").ToArray());
        CollectionAssert.AreEqual(new[] { "Workout:3", "Diet:2" }, admin.PlanTypes.Select(p => $"{p.PlanType}:{p.Count}").ToArray());
    }

    // ---------- BR-08 shape ----------

    [TestMethod]
    public void AggregateReportDtos_ExposeNoIndividualOrEncryptedProperty()
    {
        var forbidden = new[] { "ClientId", "ClientName", "UserId", "TrainerId", "Notes" };
        var problems = new List<string>();
        var seen = new HashSet<Type>();

        void Inspect(Type type)
        {
            if (!seen.Add(type)) return;
            foreach (var property in type.GetProperties())
            {
                if (forbidden.Contains(property.Name) || property.Name.EndsWith("Enc", StringComparison.Ordinal))
                {
                    problems.Add($"{type.Name}.{property.Name}");
                }

                foreach (var inner in property.PropertyType.GetGenericArguments().Append(property.PropertyType).Where(t => t.Namespace == typeof(ReportService).Namespace))
                {
                    Inspect(inner);
                }
            }
        }

        Inspect(typeof(PopularRoutinesReportDto));
        Inspect(typeof(EngagementStatsDto));

        Assert.IsEmpty(problems, string.Join(", ", problems));
        Assert.IsGreaterThan(4, seen.Count);
    }

    // ---------- Engagement (B3) ----------

    [TestMethod]
    public async Task GetEngagement_OnlyAnAdministratorGetsData()
    {
        Seed(Login(_alice, new DateTime(2026, 11, 3, 9, 0, 0)));
        using var db = NewContext();

        foreach (var (id, role) in new (string?, string?)[] { (_trainer1, AppRoles.Trainer), (_alice, AppRoles.Client), (null, null) })
        {
            var stats = await ServiceFor(db, id, role).GetEngagementAsync(From, Today);
            Assert.IsEmpty(stats.Weeks);
            Assert.IsEmpty(stats.Trainers);
        }
    }

    [TestMethod]
    public async Task GetEngagement_ActiveUsers_CountDistinctLoginsPerMondayWeek()
    {
        Seed(Login(_alice, new DateTime(2026, 11, 1, 23, 59, 0)),           // Sunday: previous week
            Login(_alice, new DateTime(2026, 11, 2, 0, 0, 0)),              // Monday 00:00: new week
            Login(_alice, new DateTime(2026, 11, 3, 8, 0, 0)), Login(_alice, new DateTime(2026, 11, 3, 18, 0, 0)),
            Login(_bob, new DateTime(2026, 11, 3, 9, 0, 0), "LoginFailed"), Login(_xavi, new DateTime(2026, 11, 3, 9, 0, 0), "LoginLockedOut"),
            Login(_trainer1, new DateTime(2026, 11, 3, 9, 0, 0)));
        using var db = NewContext();

        var stats = await ServiceFor(db, _admin, AppRoles.Administrator).GetEngagementAsync(From, Today);

        Assert.HasCount(2, stats.Weeks);
        Assert.AreEqual(new DateOnly(2026, 10, 26), stats.Weeks[0].WeekStart);
        Assert.AreEqual(1, stats.Weeks[0].ActiveUsers);
        Assert.AreEqual(1, stats.Weeks[0].ActiveClients);
        Assert.AreEqual(new DateOnly(2026, 11, 2), stats.Weeks[1].WeekStart);
        Assert.AreEqual(2, stats.Weeks[1].ActiveUsers);    // Alice (once) and the trainer; failed logins ignored
        Assert.AreEqual(1, stats.Weeks[1].ActiveClients);  // the trainer is not a Client
    }

    [TestMethod]
    public async Task GetEngagement_AverageLogs_CountsOnlyActiveClientsOfThatWeek()
    {
        var mon = new DateOnly(2026, 11, 2);
        Seed(Login(_alice, new DateTime(2026, 11, 3, 8, 0, 0)), Login(_bob, new DateTime(2026, 11, 3, 8, 0, 0)),
            Workout(_alice, mon.AddDays(1)), Workout(_alice, mon.AddDays(1)), Meal(_alice, mon.AddDays(2)), Measurement(_alice, mon, 80m),
            Workout(_bob, mon),
            Workout(_xavi, mon), Workout(_xavi, mon), Workout(_xavi, mon),   // did not log in: excluded
            Workout(_alice, new DateOnly(2026, 10, 28)));                    // previous week, Alice not active then: excluded
        using var db = NewContext();

        var stats = await ServiceFor(db, _admin, AppRoles.Administrator).GetEngagementAsync(From, Today);

        var week = stats.Weeks.Single(w => w.WeekStart == mon);
        Assert.AreEqual(2, week.ActiveClients);
        Assert.AreEqual(2.5m, week.AverageLogsPerActiveClient); // (4 + 1) / 2
        Assert.AreEqual(0m, stats.Weeks.Single(w => w.WeekStart == From).AverageLogsPerActiveClient);
    }

    [TestMethod]
    public async Task GetEngagement_NoLogins_ReturnsZeroFilledWeeksWithoutDividingByZero()
    {
        Seed(Workout(_alice, new DateOnly(2026, 11, 3)));
        using var db = NewContext();

        var stats = await ServiceFor(db, _admin, AppRoles.Administrator).GetEngagementAsync(From, Today);

        Assert.HasCount(2, stats.Weeks);
        Assert.IsTrue(stats.Weeks.All(w => w.ActiveUsers == 0 && w.ActiveClients == 0 && w.AverageLogsPerActiveClient == 0m));
    }

    [TestMethod]
    public async Task GetEngagement_Trainers_ShowNamesIncludeZeroAndCountOnlyThePeriod()
    {
        using (var db = NewContext())
        {
            AddUser(db, "Gamma Trainer", AppRoles.Trainer);
        }

        Appointment At(string provider, DateTime startUtc, AppointmentStatus status = AppointmentStatus.Pending)
        {
            var a = ValidAppointment();
            a.ClientId = _alice;
            a.ProviderId = provider;
            a.StartUtc = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc);
            a.EndUtc = a.StartUtc.AddHours(1);
            a.Status = status;
            return a;
        }

        Seed(At(_trainer1, new DateTime(2026, 10, 26, 0, 0, 0)), At(_trainer1, new DateTime(2026, 11, 4, 23, 0, 0), AppointmentStatus.Completed),
            At(_trainer1, new DateTime(2026, 11, 5, 0, 0, 0)), At(_trainer1, new DateTime(2026, 10, 25, 23, 59, 0)),
            At(_trainer2, new DateTime(2026, 11, 2, 10, 0, 0), AppointmentStatus.Cancelled), At(_trainer2, new DateTime(2026, 11, 3, 10, 0, 0), AppointmentStatus.Rejected));
        using var read = NewContext();

        var stats = await ServiceFor(read, _admin, AppRoles.Administrator).GetEngagementAsync(From, Today);

        CollectionAssert.AreEqual(new[] { "Alpha Trainer:2", "Beta Trainer:2", "Gamma Trainer:0" }, stats.Trainers.Select(t => $"{t.TrainerName}:{t.AppointmentCount}").ToArray());
    }
}
