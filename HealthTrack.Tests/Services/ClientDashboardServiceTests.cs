using System.Security.Claims;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HealthTrack.Tests.Services;

/// <summary>
/// DashboardService.GetClientAsync against a throwaway LocalDB database (REQ-FUNC-2.1 to 2.5, BR-02). The clock is fixed to
/// Wednesday 2026-11-04 12:00 UTC (local zone UTC), so "today" is 2026-11-04.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class ClientDashboardServiceTests : AdminUserServiceTestBase
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 11, 4);   // a Wednesday

    internal static readonly EncryptionService Enc =
        new(Options.Create(new EncryptionOptions { Key = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()) }));

    private string _client = string.Empty;
    private string _trainer = string.Empty;

    [TestInitialize]
    public void CreateUsers()
    {
        _trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        _client = AddUser("Alice Client", AppRoles.Client, trainerId: _trainer);
    }

    // The way the app builds the service per request, with the given caller (null role = anonymous).
    internal static DashboardService Dashboard(ApplicationDbContext db, string? userId, string? role, ILogger<FeedbackService>? feedbackLog = null)
    {
        var http = new DefaultHttpContext();
        if (userId is not null && role is not null)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Role, role)], "Test"));
        }

        var clock = new FixedTimeProvider(Now);
        var scope = new AccessScopeService(new HttpContextAccessor { HttpContext = http }, db);
        var audit = new AuditService(db, clock);
        var notifications = new NotificationService(db, clock);
        var progress = new ProgressService(db, clock);
        return new DashboardService(
            new ReportService(db, progress, scope, clock), audit,
            new AdminUserService(db, null!, notifications, audit, NullLogger<AdminUserService>.Instance),
            scope, clock, progress,
            new PlanService(db, scope, audit, notifications),
            new AppointmentService(db, Enc, notifications, audit),
            notifications,
            new FeedbackService(db, Enc, feedbackLog ?? NullLogger<FeedbackService>.Instance, scope, notifications, audit, clock));
    }

    private async Task<ClientDashboardViewModel> LoadAsync(string? clientId = null)
    {
        using var db = Context();
        return (await Dashboard(db, clientId ?? _client, AppRoles.Client).GetClientAsync())!;
    }

    private void Seed(params object[] entities)
    {
        using var db = Context();
        db.AddRange(entities);
        db.SaveChanges();
    }

    private static HealthMeasurement Measurement(string client, int daysAgo, decimal kg = 70m, decimal cm = 175m) =>
        new() { ClientId = client, MeasuredOn = Today.AddDays(-daysAgo), WeightKg = kg, HeightCm = cm };

    private static WorkoutLog Workout(string client, int daysAgo, int kcal, int? itemId = null) =>
        new() { ClientId = client, ExerciseName = "Run", LogDate = Today.AddDays(-daysAgo), DurationMinutes = 30, CaloriesBurned = kcal, WorkoutPlanItemId = itemId };

    private static MealLog Meal(string client, int daysAgo, int kcal, int? itemId = null) =>
        new() { ClientId = client, MealType = MealType.Lunch, Description = "Meal", LogDate = Today.AddDays(-daysAgo), Calories = kcal, DietPlanItemId = itemId };

    private WorkoutPlan WorkoutPlanFor(string client, bool active = true, int startDaysAgo = 30, int endInDays = 30, string title = "Strength", params WorkoutPlanItem[] items)
    {
        var plan = new WorkoutPlan { TrainerId = _trainer, ClientId = client, Title = title, IsActive = active, StartDate = Today.AddDays(-startDaysAgo), EndDate = Today.AddDays(endInDays) };
        foreach (var item in items) plan.Items.Add(item);
        return plan;
    }

    private DietPlan DietPlanFor(string client, int target, bool active = true, int startDaysAgo = 30, int endInDays = 30, string title = "Diet", params DietPlanItem[] items)
    {
        var plan = new DietPlan { TrainerId = _trainer, ClientId = client, Title = title, DailyCalorieTarget = target, IsActive = active, StartDate = Today.AddDays(-startDaysAgo), EndDate = Today.AddDays(endInDays) };
        foreach (var item in items) plan.Items.Add(item);
        return plan;
    }

    private static WorkoutPlanItem WItem(string name, DayOfWeek day = DayOfWeek.Wednesday, int? sets = null, int? reps = null, int? minutes = null) =>
        new() { ExerciseName = name, DayOfWeek = day, Sets = sets, Reps = reps, DurationMinutes = minutes };

    private static DietPlanItem DItem(MealType type, string description, int kcal) =>
        new() { MealType = type, Description = description, Calories = kcal };

    private static Appointment Appt(string client, string provider, int hoursFromNow, AppointmentStatus status = AppointmentStatus.Approved, int minutes = 60) =>
        new()
        {
            ClientId = client, ProviderId = provider, ReasonEnc = "enc-reason", Status = status,
            StartUtc = Now.UtcDateTime.AddHours(hoursFromNow), EndUtc = Now.UtcDateTime.AddHours(hoursFromNow).AddMinutes(minutes)
        };

    // ---- access ----

    [TestMethod]
    [DataRow(AppRoles.Trainer)]
    [DataRow(AppRoles.Administrator)]
    [DataRow(null)]
    public async Task GetClientAsync_IsNullForEveryoneButAClient(string? role)
    {
        var caller = role is null ? null : AddUser("Caller", role);
        using var db = Context();

        Assert.IsNull(await Dashboard(db, caller, role).GetClientAsync());
    }

    [TestMethod]
    public async Task GetClientAsync_ForAClientWithNoRowsAtAll_Works()
    {
        var model = await LoadAsync("a-user-id-that-has-no-row");

        Assert.IsNull(model.WeightKg);
        Assert.AreEqual(0, model.UnreadCount);
        Assert.AreEqual(FeedbackStatus.None, model.Feedback.Status);
    }

    // ---- tiles ----

    // Gherkin: 70 kg and 175 cm, 300 kcal burned yesterday: BMI 22.9 Normal and 300 kcal in 7 days.
    [TestMethod]
    public async Task Tiles_70kg175cm_And300kcalYesterday_ShowBmi22Point9Normal_And300Burned()
    {
        Seed(Measurement(_client, 2), Workout(_client, 1, 300));

        var model = await LoadAsync();

        Assert.AreEqual(70m, model.WeightKg);
        Assert.AreEqual(22.9m, model.Bmi);
        Assert.AreEqual("Normal", model.BmiCategory);
        Assert.AreEqual(Today.AddDays(-2), model.MeasuredOn);
        Assert.AreEqual(300, model.CaloriesBurned7Days);
    }

    [TestMethod]
    public async Task CaloriesBurned_WindowIsTodayAndThePrevious6Days()
    {
        Seed(Workout(_client, 7, 100), Workout(_client, 6, 200), Workout(_client, 1, 300), Workout(_client, 0, 400), Workout(_client, -1, 500));
        Seed(Workout(AddUser("Other Client", AppRoles.Client), 1, 9999));

        var model = await LoadAsync();

        Assert.AreEqual(900, model.CaloriesBurned7Days);
    }

    [TestMethod]
    public async Task CaloriesToday_SumsTodaysMealsLinkedOrNot_IgnoringOtherDays()
    {
        var plan = DietPlanFor(_client, 2000, items: [DItem(MealType.Lunch, "Rice", 300)]);
        Seed(plan);
        var itemId = plan.Items.Single().Id;
        Seed(Meal(_client, 0, 300, itemId), Meal(_client, 0, 200), Meal(_client, 1, 999));

        var model = await LoadAsync();

        Assert.AreEqual(500, model.CaloriesToday);
    }

    [TestMethod]
    public async Task CalorieTarget_PrefersAnActivePlan_ThenTheOneThatStartedLast()
    {
        Seed(DietPlanFor(_client, 3000, active: false, startDaysAgo: 5, title: "Inactive newest"),
             DietPlanFor(_client, 2000, startDaysAgo: 30, title: "Active old"),
             DietPlanFor(_client, 2400, startDaysAgo: 10, title: "Active newer"),
             DietPlanFor(_client, 1800, endInDays: -1, startDaysAgo: 60, title: "Expired"),
             DietPlanFor(AddUser("Other Client", AppRoles.Client), 5000));

        var model = await LoadAsync();

        Assert.AreEqual(2400, model.CalorieTarget);
    }

    [TestMethod]
    public async Task NoDietPlan_MeansNoTarget_AndNoMeals()
    {
        Seed(Meal(_client, 0, 400));

        var model = await LoadAsync();

        Assert.IsNull(model.CalorieTarget);
        Assert.AreEqual(400, model.CaloriesToday);
        Assert.IsFalse(model.Plan.HasDietPlan);
        Assert.IsEmpty(model.Plan.Meals);
    }

    [TestMethod]
    public async Task NoMeasurement_LeavesTheWeightAndBmiTilesEmpty()
    {
        var model = await LoadAsync();

        Assert.IsNull(model.WeightKg);
        Assert.IsNull(model.Bmi);
        Assert.IsNull(model.BmiCategory);
        Assert.IsNull(model.WeightChange30Days);
    }

    [TestMethod]
    public async Task WeightChange_IsLastMinusFirstInThe30DayWindow_AndNullForASinglePoint()
    {
        Seed(Measurement(_client, 40, 90m), Measurement(_client, 29, 80m), Measurement(_client, 10, 79m), Measurement(_client, 1, 78.4m));
        var lonely = AddUser("Lonely Client", AppRoles.Client);
        Seed(Measurement(lonely, 3, 70m));

        var model = await LoadAsync();
        var single = await LoadAsync(lonely);

        Assert.AreEqual(-1.6m, model.WeightChange30Days);
        Assert.AreEqual(78.4m, model.WeightKg);
        Assert.IsNull(single.WeightChange30Days);
        Assert.AreEqual(70m, single.WeightKg);
    }

    // ---- today's plan ----

    [TestMethod]
    public async Task TodaysWorkout_HasOnlyTodaysWeekday_OfActiveCoveringPlans_OfThisClient()
    {
        Seed(WorkoutPlanFor(_client, title: "Strength", items: [WItem("Squat", sets: 3, reps: 10), WItem("Row", DayOfWeek.Thursday)]),
             WorkoutPlanFor(_client, active: false, title: "Archived", items: [WItem("Archived move")]),
             WorkoutPlanFor(_client, endInDays: -3, startDaysAgo: 40, title: "Expired", items: [WItem("Expired move")]),
             WorkoutPlanFor(AddUser("Other Client", AppRoles.Client), title: "Theirs", items: [WItem("Other move")]));

        var model = await LoadAsync();

        CollectionAssert.AreEqual(new[] { "Squat" }, model.Plan.Workout.Select(w => w.Exercise).ToArray());
        Assert.AreEqual("Strength", model.Plan.WorkoutTitle);
        Assert.AreEqual("3 × 10", model.Plan.Workout.Single().Detail);
        Assert.IsTrue(model.Plan.HasWorkoutPlan);
    }

    [TestMethod]
    public async Task Done_OnlyWhenALinkedLogDatedTodayExists()
    {
        var plan = WorkoutPlanFor(_client, items: [WItem("Squat"), WItem("Lunge"), WItem("Press"), WItem("Curl")]);
        Seed(plan);
        int Id(string name) => plan.Items.Single(i => i.ExerciseName == name).Id;
        Seed(Workout(_client, 0, 100, Id("Squat")),       // linked today: done
             Workout(_client, 1, 100, Id("Lunge")),       // linked yesterday: not done
             Workout(_client, 0, 100, null));             // unlinked today: ticks nothing
        using (var db = Context())
        {
            // A log linked to the item by ANOTHER client must not tick it either.
            var other = AddUser("Other Client", AppRoles.Client);
            db.WorkoutLogs.Add(Workout(other, 0, 100, Id("Curl")));
            db.SaveChanges();
        }

        var model = await LoadAsync();

        var done = model.Plan.Workout.ToDictionary(w => w.Exercise, w => w.Done);
        Assert.IsTrue(done["Squat"]);
        Assert.IsFalse(done["Lunge"]);
        Assert.IsFalse(done["Press"]);
        Assert.IsFalse(done["Curl"]);
    }

    [TestMethod]
    public async Task Meals_ListEveryItemOfTheActivePlan_WithTheLoggedFlagFromTodaysLinkedLog()
    {
        var plan = DietPlanFor(_client, 2200, title: "Balanced", items:
            [DItem(MealType.Breakfast, "Oats", 450), DItem(MealType.Lunch, "Rice", 700), DItem(MealType.Dinner, "Fish", 650)]);
        var inactive = DietPlanFor(_client, 1500, active: false, title: "Old", items: [DItem(MealType.Snack, "Nuts", 100)]);
        Seed(plan, inactive);
        int Id(string d) => plan.Items.Single(i => i.Description == d).Id;
        Seed(Meal(_client, 0, 450, Id("Oats")), Meal(_client, 1, 700, Id("Rice")));

        var model = await LoadAsync();

        Assert.AreEqual(3, model.Plan.Meals.Count);
        Assert.AreEqual("Balanced", model.Plan.DietTitle);
        Assert.IsTrue(model.Plan.Meals.Single(m => m.Description == "Oats").Logged);
        Assert.IsFalse(model.Plan.Meals.Single(m => m.Description == "Rice").Logged);
        Assert.IsFalse(model.Plan.Meals.Any(m => m.Description == "Nuts"));
    }

    [TestMethod]
    public async Task RestDay_IsAPlanWithNoItemToday_AndNoPlanIsDifferent()
    {
        Seed(WorkoutPlanFor(_client, items: [WItem("Row", DayOfWeek.Thursday)]));
        var noPlan = AddUser("Plain Client", AppRoles.Client);

        var rest = await LoadAsync();
        var none = await LoadAsync(noPlan);

        Assert.IsTrue(rest.Plan.HasWorkoutPlan);
        Assert.IsEmpty(rest.Plan.Workout);
        Assert.IsFalse(none.Plan.HasWorkoutPlan);
    }

    // ---- appointments ----

    // Gherkin (BR-02): A has 2 approved future appointments and B has 3.
    [TestMethod]
    public async Task Appointments_ListOnlyTheClientsOwn()
    {
        var b = AddUser("Bob Client", AppRoles.Client);
        Seed(Appt(_client, _trainer, 24), Appt(_client, _trainer, 48), Appt(b, _trainer, 30), Appt(b, _trainer, 31), Appt(b, _trainer, 32));

        var model = await LoadAsync();

        Assert.HasCount(2, model.Appointments);
    }

    // Gherkin (REQ-FUNC-2.4): 7 future appointments, only the next 5, in time order.
    [TestMethod]
    public async Task Appointments_ShowTheNextFiveInTimeOrder()
    {
        Seed(Enumerable.Range(1, 7).Reverse().Select(i => (object)Appt(_client, _trainer, i * 24)).ToArray());

        var model = await LoadAsync();

        Assert.HasCount(5, model.Appointments);
        var starts = model.Appointments.Select(a => a.StartUtc).ToList();
        CollectionAssert.AreEqual(starts.OrderBy(s => s).ToList(), starts);
        Assert.AreEqual(Now.UtcDateTime.AddHours(24), starts[0]);
        Assert.AreEqual("Tess Trainer", model.Appointments[0].Provider);
    }

    [TestMethod]
    public async Task Appointments_ExcludeRejectedCancelledCompletedAndEnded()
    {
        Seed(Appt(_client, _trainer, 24, AppointmentStatus.Pending),
             Appt(_client, _trainer, 25, AppointmentStatus.Approved),
             Appt(_client, _trainer, 26, AppointmentStatus.Rejected),
             Appt(_client, _trainer, 27, AppointmentStatus.Cancelled),
             Appt(_client, _trainer, 28, AppointmentStatus.Completed),
             Appt(_client, _trainer, -3, AppointmentStatus.Approved),                       // ended 2 hours ago
             Appt(_client, _trainer, -1, AppointmentStatus.Approved, minutes: 120));        // still running: ends in 1 hour

        var model = await LoadAsync();

        CollectionAssert.AreEqual(
            new[] { AppointmentStatus.Approved, AppointmentStatus.Pending, AppointmentStatus.Approved },
            model.Appointments.Select(a => a.Status).ToArray());
    }

    // ---- notifications and feedback ----

    [TestMethod]
    public async Task Notifications_UnreadCountIsExact_AndTheLatestThreeAreNewestFirst()
    {
        var other = AddUser("Other Client", AppRoles.Client);
        Notification N(string user, string text, int minutesAgo, bool read = false) => new()
        { UserId = user, Type = NotificationType.Alert, Message = text, IsRead = read, CreatedAt = Now.UtcDateTime.AddMinutes(-minutesAgo) };
        Seed(N(_client, "oldest", 50), N(_client, "second", 40, read: true), N(_client, "third", 30), N(_client, "newest", 10), N(other, "not mine", 1));

        var model = await LoadAsync();

        Assert.AreEqual(3, model.UnreadCount);
        CollectionAssert.AreEqual(new[] { "newest", "third", "second" }, model.Notices.Select(n => n.Message).ToArray());
        Assert.IsFalse(model.Notices[0].IsRead);
        Assert.IsTrue(model.Notices[2].IsRead);
    }

    private Feedback Fb(string client, string text, int minutesAgo, string? trainer = null) =>
        new() { ClientId = client, TrainerId = trainer ?? _trainer, MessageEnc = Enc.Encrypt(text)!, CreatedAt = Now.UtcDateTime.AddMinutes(-minutesAgo) };

    // Gherkin (REQ-FUNC-2.5): the most recent feedback, decrypted, with the trainer's name.
    [TestMethod]
    public async Task Feedback_IsTheNewestMessage_Decrypted_WithTheTrainersName()
    {
        var otherTrainer = AddUser("Other Trainer", AppRoles.Trainer);
        var other = AddUser("Other Client", AppRoles.Client);
        Seed(Fb(_client, "old message", 600), Fb(_client, "latest message", 5), Fb(other, "someone else's message", 1, otherTrainer));

        var model = await LoadAsync();

        Assert.AreEqual(FeedbackStatus.Available, model.Feedback.Status);
        Assert.AreEqual("latest message", model.Feedback.Message);
        Assert.AreEqual("Tess Trainer", model.Feedback.TrainerName);
        Assert.AreEqual(Now.UtcDateTime.AddMinutes(-5), model.Feedback.CreatedAt);
    }

    [TestMethod]
    public async Task Feedback_WithCorruptedCiphertext_IsNeutral_LogsAnError_AndLeaksNothing()
    {
        Seed(new Feedback { ClientId = _client, TrainerId = _trainer, MessageEnc = "NOT-VALID-CIPHERTEXT-ZZ", CreatedAt = Now.UtcDateTime });
        var log = new ListLogger<FeedbackService>();
        using var db = Context();

        var model = (await Dashboard(db, _client, AppRoles.Client, log).GetClientAsync())!;

        Assert.AreEqual(FeedbackStatus.Unreadable, model.Feedback.Status);
        Assert.IsNull(model.Feedback.Message);
        Assert.IsTrue(log.Entries.Any(e => e.Level == LogLevel.Error));
        Assert.IsFalse(log.Entries.Any(e => e.Text.Contains("NOT-VALID-CIPHERTEXT-ZZ")), "The ciphertext reached the log.");
    }

    // ---- query discipline (no timing assertions) ----

    [TestMethod]
    public async Task Dashboard_SumsInSql_TakesInSql_AndNeverReadsUnneededEncryptedColumns()
    {
        Seed(Measurement(_client, 2), Workout(_client, 1, 300), Meal(_client, 0, 200), Appt(_client, _trainer, 24),
             Fb(_client, "hello", 1),
             new Notification { UserId = _client, Type = NotificationType.Alert, Message = "n", CreatedAt = Now.UtcDateTime });

        var sql = await CaptureSqlAsync(async db => await Dashboard(db, _client, AppRoles.Client).GetClientAsync());

        var all = string.Join("\n", sql);
        Assert.IsGreaterThanOrEqualTo(2, sql.Count(s => s.Contains("SUM(")), "Calories must be summed in SQL.");
        Assert.IsLessThanOrEqualTo(16, sql.Count, "The dashboard should need a handful of queries, not one per item:\n" + all);
        foreach (var column in new[] { "ReasonEnc", "NotesEnc", "BloodPressureEnc", "HeartRateEnc", "PasswordHash", "SecurityStamp" })
        {
            Assert.DoesNotContain(column, all, $"The Client dashboard read {column}.");
        }

        var appointmentQuery = sql.Single(s => s.Contains("[Appointments]"));
        Assert.Contains("TOP(", appointmentQuery);
        Assert.Contains("ORDER BY", appointmentQuery);
        var feedbackQuery = sql.Single(s => s.Contains("[MessageEnc]"));
        Assert.Contains("TOP(", feedbackQuery);
        Assert.HasCount(1, sql.Where(s => s.Contains("[Notifications]") && s.Contains("TOP(")).ToList());
    }
}

/// <summary>Keeps every log entry so a test can look at levels and texts.</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Text)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception) + (exception is null ? "" : " " + exception)));
}
