using System.Reflection;
using System.Security.Claims;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Tests.Services;

/// <summary>
/// REQ-FUNC-4.1, 4.2, BR-08, REQ-NF-PERF-1.3: ReportService.GetAdminOverviewAsync. The clock is fixed to Wednesday
/// 2026-11-04 12:00 UTC, so the week is Monday 2026-11-02 to Sunday 2026-11-08.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class AdminOverviewTests : AdminUserServiceTestBase
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Monday = new(2026, 11, 2);

    private string _admin = string.Empty;

    [TestInitialize]
    public void CreateAdmin() => _admin = AddUser("Root Admin", AppRoles.Administrator);

    // A ReportService for the given caller (null = anonymous), built the way the app builds it per request.
    private static ReportService Reports(ApplicationDbContext db, string? userId, string? role)
    {
        var http = new DefaultHttpContext();
        if (userId is not null && role is not null)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Role, role)], "Test"));
        }

        var clock = new FixedTimeProvider(Now);
        return new ReportService(db, new ProgressService(db, clock), new AccessScopeService(new HttpContextAccessor { HttpContext = http }, db), clock);
    }

    private async Task<AdminOverviewDto> OverviewAsync()
    {
        using var db = Context();
        return (await Reports(db, _admin, AppRoles.Administrator).GetAdminOverviewAsync())!;
    }

    private void Seed(params object[] entities)
    {
        using var db = Context();
        db.AddRange(entities);
        db.SaveChanges();
    }

    private void SetLastLogin(string userId, DateTime? value)
    {
        using var db = Context();
        db.Users.Single(u => u.Id == userId).LastLoginAt = value;
        db.SaveChanges();
    }

    private static WorkoutLog Workout(string client, DateOnly day) =>
        new() { ClientId = client, ExerciseName = "ZZ-Secret-Squats", LogDate = day, DurationMinutes = 30, CaloriesBurned = 100 };

    private static MealLog Meal(string client, DateOnly day) =>
        new() { ClientId = client, MealType = MealType.Lunch, Description = "ZZ-Secret-Pizza", LogDate = day, Calories = 500 };

    private static HealthMeasurement Measurement(string client, DateOnly day) =>
        new() { ClientId = client, MeasuredOn = day, WeightKg = 70m, HeightCm = 175m };

    // ---- role counts ----

    [TestMethod]
    public async Task RoleCounts_CountOnlyActiveAccounts_AndDeactivatedIsSeparate()
    {
        for (var i = 1; i <= 5; i++) AddUser($"Client {i}", AppRoles.Client);
        AddUser("Trainer 1", AppRoles.Trainer);
        AddUser("Trainer 2", AppRoles.Trainer);
        AddUser("Gone Client", AppRoles.Client, active: false);
        AddUser("Gone Trainer", AppRoles.Trainer, active: false);

        var overview = await OverviewAsync();

        Assert.AreEqual(5, overview.ActiveClients);
        Assert.AreEqual(2, overview.ActiveTrainers);
        Assert.AreEqual(1, overview.ActiveAdministrators);
        Assert.AreEqual(2, overview.DeactivatedUsers);
    }

    // ---- active users in 7 days ----

    [TestMethod]
    public async Task ActiveUsers7Days_BoundaryIsInclusive_NullAndDeactivatedNeverCount()
    {
        var cutoff = Now.UtcDateTime.AddDays(-7);
        var onBoundary = AddUser("On Boundary", AppRoles.Client);
        var justOutside = AddUser("Just Outside", AppRoles.Client);
        var neverLoggedIn = AddUser("Never", AppRoles.Client);
        var deactivated = AddUser("Deactivated Recent", AppRoles.Client, active: false);
        var recent = AddUser("Recent", AppRoles.Trainer);
        SetLastLogin(onBoundary, cutoff);
        SetLastLogin(justOutside, cutoff.AddSeconds(-1));
        SetLastLogin(neverLoggedIn, null);
        SetLastLogin(deactivated, Now.UtcDateTime.AddHours(-1));
        SetLastLogin(recent, Now.UtcDateTime.AddHours(-1));

        var overview = await OverviewAsync();

        Assert.AreEqual(2, overview.ActiveUsers7Days);
    }

    // ---- appointments by status ----

    [TestMethod]
    public async Task AppointmentsByStatus_HasAllFiveStatuses_ZeroFilled_InEnumOrder()
    {
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        var client = AddUser("Alice Client", AppRoles.Client);
        var start = new DateTime(2030, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        Appointment Appt(AppointmentStatus s, int n) => new()
        {
            ClientId = client, ProviderId = trainer, ReasonEnc = "enc", Status = s,
            StartUtc = start.AddDays(n), EndUtc = start.AddDays(n).AddHours(1)
        };
        Seed(Appt(AppointmentStatus.Pending, 0), Appt(AppointmentStatus.Pending, 1), Appt(AppointmentStatus.Pending, 2),
             Appt(AppointmentStatus.Approved, 3), Appt(AppointmentStatus.Cancelled, 4), Appt(AppointmentStatus.Cancelled, 5));

        var overview = await OverviewAsync();

        CollectionAssert.AreEqual(
            new[] { "Pending:3", "Approved:1", "Rejected:0", "Cancelled:2", "Completed:0" },
            overview.AppointmentsByStatus.Select(s => $"{s.Status}:{s.Count}").ToArray());
    }

    [TestMethod]
    public async Task AppointmentsByStatus_WithNoAppointments_IsStillFiveZeroRows()
    {
        var overview = await OverviewAsync();

        Assert.HasCount(5, overview.AppointmentsByStatus);
        Assert.IsTrue(overview.AppointmentsByStatus.All(s => s.Count == 0));
    }

    // ---- logs this week ----

    [TestMethod]
    public async Task LogsThisWeek_CountsPerDayAndType_AcrossClients_ExcludingOtherWeeks()
    {
        var a = AddUser("Alice Client", AppRoles.Client);
        var b = AddUser("Bob Client", AppRoles.Client);
        Seed(
            Workout(a, new DateOnly(2026, 11, 1)),                       // Sunday before the week: excluded
            Workout(a, Monday), Workout(b, Monday),                      // Monday x2
            Workout(a, new DateOnly(2026, 11, 4)),                       // today (Wednesday)
            Workout(b, new DateOnly(2026, 11, 8)),                       // Sunday of the week
            Workout(a, new DateOnly(2026, 11, 9)),                       // Monday after: excluded
            Meal(a, Monday), Meal(a, new DateOnly(2026, 11, 3)), Meal(b, new DateOnly(2026, 11, 3)),
            Measurement(a, new DateOnly(2026, 11, 4)), Measurement(b, new DateOnly(2026, 11, 9)));

        var overview = await OverviewAsync();

        CollectionAssert.AreEqual(new[] { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" }, overview.DayLabels.ToArray());
        CollectionAssert.AreEqual(new[] { 3, 2, 2, 0, 0, 0, 1 }, overview.LogsPerDay.ToArray());
        Assert.AreEqual(4, overview.WorkoutLogs);
        Assert.AreEqual(3, overview.MealLogs);
        Assert.AreEqual(1, overview.MeasurementLogs);
        Assert.AreEqual(overview.LogsPerDay.Sum(), overview.WorkoutLogs + overview.MealLogs + overview.MeasurementLogs);
    }

    [TestMethod]
    public async Task LogsThisWeek_WithNoLogs_IsSevenZeros()
    {
        var overview = await OverviewAsync();

        Assert.HasCount(7, overview.LogsPerDay);
        Assert.AreEqual(0, overview.LogsPerDay.Sum());
    }

    // ---- access ----

    [TestMethod]
    [DataRow(AppRoles.Trainer)]
    [DataRow(AppRoles.Client)]
    [DataRow(null)]
    public async Task Overview_IsNullForEveryoneButTheAdministrator(string? role)
    {
        var caller = role is null ? null : AddUser("Caller", role);
        using var db = Context();

        var overview = await Reports(db, caller, role).GetAdminOverviewAsync();

        Assert.IsNull(overview);
    }

    // BR-08: only integers, strings and labels can travel through the DTO.
    [TestMethod]
    public void AdminOverviewDto_ExposesOnlyCountsAndLabels()
    {
        var allowed = new[] { typeof(int), typeof(string), typeof(IReadOnlyList<int>), typeof(IReadOnlyList<string>), typeof(IReadOnlyList<StatusCount>) };

        var offenders = typeof(AdminOverviewDto).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => !allowed.Contains(p.PropertyType))
            .Select(p => $"{p.Name}: {p.PropertyType.Name}")
            .ToList();

        Assert.IsEmpty(offenders, string.Join("; ", offenders));
        Assert.AreEqual(typeof(int), typeof(StatusCount).GetProperty("Count")!.PropertyType);
    }

    // ---- query shape ----

    [TestMethod]
    public async Task Overview_SendsOnlyCountedOrGroupedSql_AndNeverReadsEntriesOrPersonalColumns()
    {
        var a = AddUser("Alice Client", AppRoles.Client);
        Seed(Workout(a, Monday), Meal(a, Monday), Measurement(a, Monday));

        var sql = await CaptureSqlAsync(async db => await Reports(db, _admin, AppRoles.Administrator).GetAdminOverviewAsync());

        Assert.IsNotEmpty(sql);
        foreach (var command in sql)
        {
            Assert.Contains("COUNT(", command, "Every overview query must count in SQL:\n" + command);
            foreach (var column in new[] { "ExerciseName", "Description", "NotesEnc", "BloodPressureEnc", "HeartRateEnc", "ReasonEnc", "WeightKg", "FullName", "Email", "PasswordHash" })
            {
                Assert.DoesNotContain(column, command, $"The overview read {column}:\n{command}");
            }
        }

        Assert.IsGreaterThanOrEqualTo(3, sql.Count(s => s.Contains("GROUP BY")), "Logs, roles and appointments must be grouped in SQL.");
    }
}
