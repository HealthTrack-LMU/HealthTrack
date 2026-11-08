using System.Security.Claims;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace HealthTrack.Tests.Services;

/// <summary>
/// TrainerClientService against a throwaway LocalDB database (REQ-FUNC-3.3, REQ-NF-SEC-3.10, BR-03, BR-09).
/// The clock is fixed to Wednesday 2026-11-04 12:00 UTC (local zone UTC).
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class TrainerClientServiceTests : AdminUserServiceTestBase
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 11, 4);
    private const string ViewedAction = "TrainerViewedClient";

    private string _trainer = string.Empty;
    private string _client = string.Empty;
    private string _stranger = string.Empty;

    [TestInitialize]
    public void CreateUsers()
    {
        _trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        _client = AddUser("Alice Client", AppRoles.Client, trainerId: _trainer);
        _stranger = AddUser("Stranger Client", AppRoles.Client);
    }

    // The way the app builds the services per request, with the given caller (null role = anonymous).
    private sealed record Parts(
        AccessScopeService Scope, AuditService Audit, NotificationService Notifications, FixedTimeProvider Clock);

    private static Parts PartsFor(ApplicationDbContext db, string? userId, string? role, DateTimeOffset? now)
    {
        var http = new DefaultHttpContext();
        if (userId is not null && role is not null)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Role, role)], "Test"));
        }

        var clock = new FixedTimeProvider(now ?? Now);
        return new Parts(new AccessScopeService(new HttpContextAccessor { HttpContext = http }, db), new AuditService(db, clock),
            new NotificationService(db, clock), clock);
    }

    internal static FeedbackService FeedbackServiceFor(ApplicationDbContext db, string? userId, string? role = AppRoles.Trainer, DateTimeOffset? now = null)
    {
        var p = PartsFor(db, userId, role, now);
        return new FeedbackService(db, ClientDashboardServiceTests.Enc, NullLogger<FeedbackService>.Instance, p.Scope, p.Notifications, p.Audit, p.Clock);
    }

    internal static TrainerClientService Service(ApplicationDbContext db, string? userId, string? role = AppRoles.Trainer, DateTimeOffset? now = null)
    {
        var p = PartsFor(db, userId, role, now);
        return new TrainerClientService(
            db, p.Scope, p.Audit, new ProgressService(db, p.Clock), FeedbackServiceFor(db, userId, role, now),
            new PlanService(db, p.Scope, p.Audit, p.Notifications), ClientDashboardServiceTests.Enc, p.Clock,
            NullLogger<TrainerClientService>.Instance);
    }

    private async Task<TrainerClientResult> DetailAsync(string clientId, int workoutPage = 1, int mealPage = 1, int measurementPage = 1, string? trainer = null,
        params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
    {
        using var db = Context(interceptors);
        return await Service(db, trainer ?? _trainer).GetDetailAsync(clientId, workoutPage, mealPage, measurementPage);
    }

    private async Task<List<AuditLog>> ViewRows() => (await AuditRows()).Where(a => a.Action == ViewedAction).ToList();

    private void Seed(params object[] entities)
    {
        using var db = Context();
        db.AddRange(entities);
        db.SaveChanges();
    }

    private static string Enc(string text) => ClientDashboardServiceTests.Enc.Encrypt(text)!;

    // ---- the uniform 403 and the audit row (REQ-NF-SEC-3.10) ----

    [TestMethod]
    public async Task Unassigned_AndUnknownClients_AreForbidden_WithNoAuditRowAndNoData()
    {
        Seed(new HealthMeasurement { ClientId = _stranger, MeasuredOn = Today, WeightKg = 143.7m, HeightCm = 175m });

        foreach (var id in new[] { _stranger, "no-such-user", "", " " })
        {
            var result = await DetailAsync(id);

            Assert.AreEqual(TrainerClientOutcome.Forbidden, result.Outcome, $"Id '{id}'");
            Assert.IsNull(result.Detail);
        }

        Assert.IsEmpty(await ViewRows());
    }

    [TestMethod]
    public async Task OtherRoles_AreForbidden()
    {
        using var db = Context();
        var admin = AddUser("Boss", AppRoles.Administrator);

        foreach (var (user, role) in new[] { (_client, AppRoles.Client), (admin, AppRoles.Administrator), ((string?)null, (string?)null) })
        {
            var result = await Service(db, user, role).GetDetailAsync(_client, 1, 1, 1);
            Assert.AreEqual(TrainerClientOutcome.Forbidden, result.Outcome, role);
        }

        Assert.IsEmpty(await ViewRows());
    }

    [TestMethod]
    public async Task AssignedClient_WritesExactlyOneTrainerViewedClientRow_WithUserClientAndTime()
    {
        var result = await DetailAsync(_client);

        Assert.AreEqual(TrainerClientOutcome.Ok, result.Outcome);
        var row = (await ViewRows()).Single();
        Assert.AreEqual(_trainer, row.UserId);
        Assert.AreEqual(_client, row.Detail);
        Assert.AreEqual(Now.UtcDateTime, row.CreatedAt);
    }

    [TestMethod]
    public async Task EachPageLoad_IsOneRow_ButPagingWithinAVisitAddsNone()
    {
        await DetailAsync(_client);                                   // the page load: row 1
        await DetailAsync(_client, workoutPage: 2);                  // paging within the visit: no row
        await DetailAsync(_client, mealPage: 3, measurementPage: 2);  // more paging: no row

        Assert.HasCount(1, await ViewRows());
    }

    [TestMethod]
    public async Task ADeepLinkToPageTwo_WithNoRecentVisit_IsStillAudited()
    {
        await DetailAsync(_client, workoutPage: 2);

        Assert.HasCount(1, await ViewRows());
    }

    [TestMethod]
    public async Task AFreshVisitAfterTheVisitWindow_IsAuditedAgain()
    {
        await DetailAsync(_client);
        using (var db = Context())
        {
            var later = await Service(db, _trainer, now: Now.AddHours(2)).GetDetailAsync(_client, 1, 1, 1);
            Assert.AreEqual(TrainerClientOutcome.Ok, later.Outcome);
        }

        Assert.HasCount(2, await ViewRows());
    }

    [TestMethod]
    public async Task WhenTheAuditWriteFails_NoClientDataIsReturned()
    {
        Seed(new HealthMeasurement { ClientId = _client, MeasuredOn = Today, WeightKg = 143.7m, HeightCm = 175m });
        var fail = new FailingSaveInterceptor(e => e.State == EntityState.Added && e.Entity is AuditLog);

        var result = await DetailAsync(_client, interceptors: [fail]);

        Assert.AreEqual(TrainerClientOutcome.AuditFailed, result.Outcome);
        Assert.IsNull(result.Detail);
        Assert.IsEmpty(await ViewRows());
    }

    // ---- content ----

    [TestMethod]
    public async Task Logs_AreNewestFirst_TenPerPage_WithIndependentPages()
    {
        Seed(Enumerable.Range(1, 25).Select(i => (object)new WorkoutLog { ClientId = _client, ExerciseName = $"W{i:00}", LogDate = Today.AddDays(-i), DurationMinutes = 20, CaloriesBurned = 100 }).ToArray());
        Seed(Enumerable.Range(1, 12).Select(i => (object)new MealLog { ClientId = _client, MealType = MealType.Lunch, Description = $"M{i:00}", LogDate = Today.AddDays(-i), Calories = 400 }).ToArray());
        Seed(Enumerable.Range(1, 11).Select(i => (object)new HealthMeasurement { ClientId = _client, MeasuredOn = Today.AddDays(-i), WeightKg = 70m + i, HeightCm = 175m }).ToArray());

        var first = (await DetailAsync(_client)).Detail!;
        var third = (await DetailAsync(_client, workoutPage: 3, mealPage: 2, measurementPage: 1)).Detail!;

        Assert.HasCount(10, first.Workouts.Items);
        Assert.AreEqual("W01", first.Workouts.Items[0].Exercise);
        Assert.AreEqual(3, first.Workouts.Pages);
        Assert.HasCount(10, first.Meals.Items);
        Assert.AreEqual(2, first.Meals.Pages);
        Assert.AreEqual(2, first.Measurements.Pages);
        Assert.HasCount(5, third.Workouts.Items);
        Assert.AreEqual(3, third.Workouts.Page);
        Assert.HasCount(2, third.Meals.Items);
        Assert.HasCount(10, third.Measurements.Items);   // untouched by the other lists' paging
        Assert.IsTrue(first.Workouts.Items.Select(w => w.Date).SequenceEqual(first.Workouts.Items.Select(w => w.Date).OrderByDescending(d => d)));
    }

    [TestMethod]
    public async Task OtherClientsRows_NeverAppear()
    {
        Seed(new WorkoutLog { ClientId = _stranger, ExerciseName = "ZZ-Other-Lift", LogDate = Today, DurationMinutes = 20, CaloriesBurned = 100 },
             new WorkoutLog { ClientId = _client, ExerciseName = "Mine", LogDate = Today, DurationMinutes = 20, CaloriesBurned = 100 });

        var detail = (await DetailAsync(_client)).Detail!;

        CollectionAssert.AreEqual(new[] { "Mine" }, detail.Workouts.Items.Select(w => w.Exercise).ToArray());
    }

    [TestMethod]
    public async Task NotesBloodPressureAndHeartRate_AreDecrypted_AndUnreadableValuesSayUnavailable()
    {
        Seed(new WorkoutLog { ClientId = _client, ExerciseName = "Good", LogDate = Today, DurationMinutes = 20, CaloriesBurned = 100, NotesEnc = Enc("Felt strong") },
             new WorkoutLog { ClientId = _client, ExerciseName = "Broken", LogDate = Today.AddDays(-1), DurationMinutes = 20, CaloriesBurned = 100, NotesEnc = "NOT-VALID-CIPHERTEXT" },
             new WorkoutLog { ClientId = _client, ExerciseName = "NoNotes", LogDate = Today.AddDays(-2), DurationMinutes = 20, CaloriesBurned = 100 },
             new HealthMeasurement { ClientId = _client, MeasuredOn = Today, WeightKg = 70m, HeightCm = 175m, BloodPressureEnc = Enc("120/80"), HeartRateEnc = Enc("64") },
             new HealthMeasurement { ClientId = _client, MeasuredOn = Today.AddDays(-1), WeightKg = 71m, HeightCm = 175m, BloodPressureEnc = "garbage", HeartRateEnc = "garbage" });

        var detail = (await DetailAsync(_client)).Detail!;

        var notes = detail.Workouts.Items.ToDictionary(w => w.Exercise, w => w.Notes);
        Assert.AreEqual("Felt strong", notes["Good"]);
        Assert.AreEqual("Unavailable", notes["Broken"]);
        Assert.AreEqual("—", notes["NoNotes"]);
        Assert.AreEqual("120/80", detail.Measurements.Items[0].BloodPressure);
        Assert.AreEqual("64", detail.Measurements.Items[0].HeartRate);
        Assert.AreEqual("Unavailable", detail.Measurements.Items[1].BloodPressure);
        Assert.AreEqual("Unavailable", detail.Measurements.Items[1].HeartRate);
        Assert.AreEqual(22.9m, detail.Measurements.Items[0].Bmi);
    }

    [TestMethod]
    public async Task Header_HasTheComputedBmi_TheSevenDayAdherence_AndPlanShortcutFlag()
    {
        Seed(new HealthMeasurement { ClientId = _client, MeasuredOn = Today.AddDays(-2), WeightKg = 70m, HeightCm = 175m });

        var detail = (await DetailAsync(_client)).Detail!;

        Assert.AreEqual("Alice Client", detail.Name);
        Assert.AreEqual(70m, detail.WeightKg);
        Assert.AreEqual(22.9m, detail.Bmi);
        Assert.AreEqual("Normal", detail.BmiCategory);
        Assert.IsNull(detail.Adherence);
        Assert.AreEqual("No plan", detail.AdherenceDisplay);
        Assert.IsTrue(detail.CanPlan);
    }

    [TestMethod]
    public async Task ADeactivatedAssignedClient_IsViewable_ButHasNoPlanShortcuts()
    {
        var gone = AddUser("Gone Client", AppRoles.Client, active: false, trainerId: _trainer);
        Seed(new WorkoutLog { ClientId = gone, ExerciseName = "History", LogDate = Today, DurationMinutes = 20, CaloriesBurned = 100 });

        var result = await DetailAsync(gone);

        Assert.AreEqual(TrainerClientOutcome.Ok, result.Outcome);
        Assert.IsFalse(result.Detail!.IsActive);
        Assert.IsFalse(result.Detail.CanPlan);
        Assert.HasCount(1, result.Detail.Workouts.Items);
    }

    [TestMethod]
    public async Task FeedbackHistory_IsThisTrainersOwn_ToThisClient_NewestFirst_Decrypted()
    {
        var other = AddUser("Other Trainer", AppRoles.Trainer);
        Seed(new Feedback { TrainerId = _trainer, ClientId = _client, MessageEnc = Enc("older"), CreatedAt = Now.UtcDateTime.AddDays(-3) },
             new Feedback { TrainerId = _trainer, ClientId = _client, MessageEnc = Enc("newer"), CreatedAt = Now.UtcDateTime.AddHours(-1) },
             new Feedback { TrainerId = _trainer, ClientId = _client, MessageEnc = "NOT-VALID-CIPHERTEXT", CreatedAt = Now.UtcDateTime.AddDays(-9) },
             new Feedback { TrainerId = other, ClientId = _client, MessageEnc = Enc("from someone else"), CreatedAt = Now.UtcDateTime },
             new Feedback { TrainerId = _trainer, ClientId = _stranger, MessageEnc = Enc("to someone else"), CreatedAt = Now.UtcDateTime });

        var history = (await DetailAsync(_client)).Detail!.Feedback;

        CollectionAssert.AreEqual(new string?[] { "newer", "older", null }, history.Select(f => f.Message).ToArray());
    }

    // ---- query discipline ----

    [TestMethod]
    public async Task Detail_PagesInSql_AndReadsNothingElse()
    {
        Seed(Enumerable.Range(1, 25).Select(i => (object)new WorkoutLog { ClientId = _client, ExerciseName = $"W{i:00}", LogDate = Today.AddDays(-i), DurationMinutes = 20, CaloriesBurned = 100 }).ToArray());

        var sql = await CaptureSqlAsync(async db => await Service(db, _trainer).GetDetailAsync(_client, 2, 1, 1));

        var all = string.Join("\n", sql);
        Assert.IsTrue(sql.Any(s => s.Contains("OFFSET") && s.Contains("[WorkoutLogs]")), "The workout page must use OFFSET/FETCH in SQL.");
        foreach (var column in new[] { "PasswordHash", "SecurityStamp", "ReasonEnc" })
        {
            Assert.DoesNotContain(column, all, $"The detail page read {column}.");
        }
    }
}
