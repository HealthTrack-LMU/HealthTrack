using System.Security.Claims;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Services;

/// <summary>
/// Evidence for REQ-NF-PERF-1.3 and REQ-NF-SEC-3.3: captures the SQL that the Component 7 methods really send and checks that
/// aggregation happens in the database and that encrypted columns are never read. Today is 2026-11-04.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class QueryShapeTests
{
    private const string Server = "Server=(localdb)\\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=15";
    private static readonly string[] EncryptedColumns = ["NotesEnc", "ReasonEnc", "BloodPressureEnc", "HeartRateEnc", "MessageEnc"];
    private static readonly DateOnly Today = new(2026, 11, 4);
    private static readonly DateOnly From = new(2026, 10, 26);

    // Every command text of every test method, for the across-all check.
    private static readonly List<string> AllSql = [];

    private string _connectionString = string.Empty;
    private bool _created;
    private string _trainer = string.Empty;
    private string _admin = string.Empty;
    private string _alice = string.Empty;
    private string _bob = string.Empty;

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
        using var db = Context(null);
        db.Database.EnsureCreated();

        _trainer = AddUser(db, "Tess Trainer", AppRoles.Trainer);
        _admin = AddUser(db, "Ada Admin", AppRoles.Administrator);
        _alice = AddUser(db, "Alice Client", AppRoles.Client, _trainer);
        _bob = AddUser(db, "Bob Client", AppRoles.Client, _trainer);

        // Encrypted columns are filled on purpose, so reading one would be visible in the results and in the SQL.
        var plan = new WorkoutPlan { TrainerId = _trainer, ClientId = _alice, Title = "Plan", StartDate = From, EndDate = new DateOnly(2026, 11, 30) };
        plan.Items.Add(new WorkoutPlanItem { DayOfWeek = DayOfWeek.Monday, ExerciseName = "Squat" });
        db.AddRange(
            plan,
            new DietPlan { TrainerId = _trainer, ClientId = _alice, Title = "Diet", DailyCalorieTarget = 2000, StartDate = From, EndDate = new DateOnly(2026, 11, 30) },
            new WorkoutLog { ClientId = _alice, ExerciseName = "Squat", LogDate = new DateOnly(2026, 11, 2), DurationMinutes = 30, CaloriesBurned = 200, NotesEnc = "enc-notes" },
            new WorkoutLog { ClientId = _bob, ExerciseName = "Lunge", LogDate = new DateOnly(2026, 11, 3), DurationMinutes = 20, CaloriesBurned = 100, NotesEnc = "enc-notes" },
            new MealLog { ClientId = _alice, MealType = MealType.Lunch, Description = "Meal", LogDate = new DateOnly(2026, 11, 3), Calories = 600 },
            new HealthMeasurement { ClientId = _alice, MeasuredOn = new DateOnly(2026, 10, 28), WeightKg = 80m, HeightCm = 175m, BloodPressureEnc = "enc-bp", HeartRateEnc = "enc-hr" },
            new HealthMeasurement { ClientId = _alice, MeasuredOn = new DateOnly(2026, 11, 3), WeightKg = 79m, HeightCm = 175m, BloodPressureEnc = "enc-bp", HeartRateEnc = "enc-hr" },
            new AuditLog { UserId = _alice, Action = "Login", CreatedAt = new DateTime(2026, 11, 3, 8, 0, 0, DateTimeKind.Utc) },
            new Appointment
            {
                ClientId = _alice, ProviderId = _trainer, ReasonEnc = "enc-reason",
                StartUtc = new DateTime(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc), EndUtc = new DateTime(2026, 11, 3, 11, 0, 0, DateTimeKind.Utc)
            });
        db.SaveChanges();
    }

    [TestCleanup]
    public void DropDatabase()
    {
        if (_created)
        {
            using var db = Context(null);
            db.Database.EnsureDeleted();
        }
    }

    // A context that records every executed command text into the given list.
    private ApplicationDbContext Context(List<string>? sink)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(_connectionString);
        if (sink is not null)
        {
            options.LogTo(message => { lock (sink) { sink.Add(message); } }, [RelationalEventId.CommandExecuted], Microsoft.Extensions.Logging.LogLevel.Information);
        }

        return new ApplicationDbContext(options.Options);
    }

    private static string AddUser(ApplicationDbContext db, string fullName, string role, string? trainerId = null)
    {
        var user = ValidUser();
        var key = fullName.Replace(' ', '.').ToLowerInvariant();
        user.UserName = key;
        user.Email = $"{key}@example.com";
        user.FullName = fullName;
        user.TrainerId = trainerId;
        db.Users.Add(user);
        var roleRow = db.Roles.FirstOrDefault(r => r.Name == role) ?? db.Roles.Add(new IdentityRole { Name = role, NormalizedName = role.ToUpperInvariant() }).Entity;
        db.SaveChanges();
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = roleRow.Id });
        db.SaveChanges();
        return user.Id;
    }

    private static readonly FixedTimeProvider Clock = new(new DateTimeOffset(Today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero));

    private ReportService Reports(ApplicationDbContext db, string userId, string role)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Role, role)], "Test"))
        };
        return new ReportService(db, new ProgressService(db, Clock), new AccessScopeService(new HttpContextAccessor { HttpContext = http }, db), Clock);
    }

    // Runs one call against a logging context and returns the SQL it sent.
    private async Task<List<string>> CaptureAsync(Func<ApplicationDbContext, Task> call)
    {
        var sql = new List<string>();
        using (var db = Context(sql))
        {
            await call(db);
        }

        lock (AllSql) { AllSql.AddRange(sql); }
        Assert.IsNotEmpty(sql, "No SQL was captured; the logging hook did not work.");
        NoEncryptedColumn(sql);
        return sql;
    }

    private static void NoEncryptedColumn(IEnumerable<string> sql)
    {
        var text = string.Join("\n", sql);
        foreach (var column in EncryptedColumns)
        {
            Assert.DoesNotContain(column, text, $"A Component 7 query read {column}.");
        }
    }

    private static bool Has(IEnumerable<string> sql, params string[] parts) => sql.Any(s => parts.All(p => s.Contains(p, StringComparison.Ordinal)));

    [TestMethod]
    public async Task GetWeeklyCalories_SumsInSql_AndNeverSelectsNotes()
    {
        var sql = await CaptureAsync(db => new ProgressService(db, Clock).GetWeeklyCaloriesAsync(_alice));

        Assert.IsTrue(Has(sql, "GROUP BY", "SUM(", "WorkoutLogs"), string.Join("\n", sql));
    }

    [TestMethod]
    public async Task GetDailyCalorieComparison_SumsMealsInSql()
    {
        var sql = await CaptureAsync(db => new ProgressService(db, Clock).GetDailyCalorieComparisonAsync(_alice));

        Assert.IsTrue(Has(sql, "GROUP BY", "SUM(", "MealLogs"), string.Join("\n", sql));
    }

    [TestMethod]
    public async Task GetWeightTrend_FiltersOnClientWithAParameter_AndSkipsBloodPressureAndHeartRate()
    {
        var sql = await CaptureAsync(db => new ProgressService(db, Clock).GetWeightTrendAsync(_alice, 90));

        Assert.IsTrue(sql.Any(s => Regex.IsMatch(s, @"\[ClientId\] = @")), "The ClientId filter must be a SQL parameter.\n" + string.Join("\n", sql));
        Assert.IsFalse(Has(sql, "HealthMeasurements", "SELECT *"), "No SELECT * on measurements.");
    }

    [TestMethod]
    [DataRow("Trainer")]
    [DataRow("Administrator")]
    public async Task GetPopularRoutines_GroupsCountsAndLimitsRowsInSql(string role)
    {
        var sql = await CaptureAsync(db => Reports(db, role == "Trainer" ? _trainer : _admin, role).GetPopularRoutinesAsync(From, Today));

        Assert.IsTrue(Has(sql, "GROUP BY", "COUNT(", "TOP("), string.Join("\n", sql));
        Assert.IsFalse(Has(sql, "WorkoutLogs", "DurationMinutes"), "Only the grouped exercise name and count may leave the database.");
        Assert.IsFalse(sql.Any(s => s.Contains("[ClientId]") && s.Contains("WorkoutLogs") && s.Contains("SELECT") && !s.Contains("GROUP BY") && !s.Contains("COUNT(")),
            "An individual workout log query was found.");
    }

    [TestMethod]
    public async Task GetClientPerformance_AggregatesWorkoutsInSql()
    {
        var sql = await CaptureAsync(db => Reports(db, _trainer, "Trainer").GetClientPerformanceAsync(From, Today));

        Assert.IsTrue(Has(sql, "WorkoutLogs", "GROUP BY", "SUM("), string.Join("\n", sql));
    }

    [TestMethod]
    public async Task GetEngagement_AggregatesTheLogTablesInSql()
    {
        var sql = await CaptureAsync(db => Reports(db, _admin, "Administrator").GetEngagementAsync(From, Today));

        // The audit logins use SELECT DISTINCT (set-based, one row per user and day); logs and appointments use GROUP BY.
        Assert.IsTrue(Has(sql, "AuditLogs", "DISTINCT"), string.Join("\n", sql));
        Assert.IsTrue(Has(sql, "WorkoutLogs", "GROUP BY"));
        Assert.IsTrue(Has(sql, "MealLogs", "GROUP BY"));
        Assert.IsTrue(Has(sql, "HealthMeasurements", "GROUP BY"));
        Assert.IsTrue(Has(sql, "Appointments", "GROUP BY"));
    }

    // Runs last in spirit: whatever ran before in this process, no command ever mentioned an encrypted column.
    [TestMethod]
    public async Task AllComponent7Methods_TogetherNeverTouchAnEncryptedColumn()
    {
        var sql = await CaptureAsync(async db =>
        {
            var progress = new ProgressService(db, Clock);
            await progress.GetCurrentBmiAsync(_alice);
            await progress.GetWeightTrendAsync(_alice, 30);
            await progress.GetWeeklyCaloriesAsync(_alice);
            await progress.GetDailyCalorieComparisonAsync(_alice);
            await progress.GetAdherenceAsync(_alice, From, Today);
            await Reports(db, _trainer, "Trainer").GetClientPerformanceAsync(From, Today);
            await Reports(db, _trainer, "Trainer").GetPopularRoutinesAsync(From, Today);
            await Reports(db, _admin, "Administrator").GetPopularRoutinesAsync(From, Today);
            await Reports(db, _admin, "Administrator").GetEngagementAsync(From, Today);
        });

        Assert.IsGreaterThan(10, sql.Count);
        NoEncryptedColumn(sql);
        lock (AllSql) { NoEncryptedColumn(AllSql); }
    }
}
