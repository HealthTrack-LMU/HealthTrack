using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Tests.Services;

/// <summary>Fixed clock in UTC so reminder tests never depend on the machine's time zone.</summary>
public sealed class FixedClock(DateTime utc) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(utc, DateTimeKind.Utc));

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

// REQ-FUNC-8.1, 8.3, 8.5, BR-10, Appendix C.4: GenerateDueRemindersAsync. In-memory provider.
[TestClass]
public sealed class NotificationReminderTests
{
    private const string Alice = "rem-alice";
    private const string Bob = "rem-bob";
    private const string Trainer = "rem-trainer";

    private static readonly DateTime Now = new(2026, 11, 10, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);

    private static ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("HealthTrack_ReminderTests_" + Guid.NewGuid()).Options);

    private static NotificationService ServiceFor(ApplicationDbContext db, DateTime? now = null) =>
        new(db, null, new FixedClock(now ?? Now));

    private static Task GenerateAsync(ApplicationDbContext db, string userId, DateTime? now = null) =>
        ServiceFor(db, now).GenerateDueRemindersAsync(userId, now ?? Now);

    private static async Task AddUserAsync(ApplicationDbContext db, string id,
        bool workout = true, bool meal = true, bool appointment = true)
    {
        db.Users.Add(new ApplicationUser
        {
            Id = id, UserName = id, FullName = id, WorkoutReminders = workout, MealReminders = meal,
            AppointmentReminders = appointment
        });
        await db.SaveChangesAsync();
    }

    private static async Task<int> AddAppointmentAsync(ApplicationDbContext db, double minutesFromNow,
        AppointmentStatus status = AppointmentStatus.Approved, string client = Alice, string provider = Trainer)
    {
        var start = Now.AddMinutes(minutesFromNow);
        var appointment = new Appointment
        {
            ClientId = client, ProviderId = provider, StartUtc = start, EndUtc = start.AddMinutes(45), Status = status
        };
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment.Id;
    }

    private static async Task<int> AddWorkoutItemAsync(ApplicationDbContext db, DayOfWeek day, bool active = true,
        DateOnly? start = null, DateOnly? end = null, string client = Alice)
    {
        var plan = new WorkoutPlan
        {
            ClientId = client, TrainerId = Trainer, Title = "Leg day plan", IsActive = active,
            StartDate = start ?? Today.AddDays(-3), EndDate = end ?? Today.AddDays(30)
        };
        plan.Items.Add(new WorkoutPlanItem { DayOfWeek = day, ExerciseName = "Squats" });
        db.WorkoutPlans.Add(plan);
        await db.SaveChangesAsync();
        return plan.Items.Single().Id;
    }

    private static async Task<List<int>> AddMealItemsAsync(ApplicationDbContext db, int count, bool active = true,
        DateOnly? start = null, DateOnly? end = null, string client = Alice)
    {
        var plan = new DietPlan
        {
            ClientId = client, TrainerId = Trainer, Title = "Cut", IsActive = active, DailyCalorieTarget = 2000,
            StartDate = start ?? Today.AddDays(-3), EndDate = end ?? Today.AddDays(30)
        };
        for (var i = 0; i < count; i++)
        {
            plan.Items.Add(new DietPlanItem { MealType = (MealType)i, Description = "Grilled chicken salad" });
        }

        db.DietPlans.Add(plan);
        await db.SaveChangesAsync();
        return plan.Items.Select(i => i.Id).ToList();
    }

    private static Task<List<Notification>> RowsAsync(ApplicationDbContext db, string userId) =>
        db.Notifications.AsNoTracking().Where(n => n.UserId == userId).ToListAsync();

    private static async Task<List<string?>> KeysAsync(ApplicationDbContext db, string userId) =>
        (await RowsAsync(db, userId)).Select(n => n.ReminderKey).OrderBy(k => k).ToList();

    // ---- Appointments ----

    // SRS acceptance scenario: 23 hours away, three generations, one 24 h reminder and no 1 h reminder.
    [TestMethod]
    public async Task GivenApproved23HoursAway_WhenGeneratedThreeTimes_ThenOneApptTwentyFourAndNoApptOne()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        var id = await AddAppointmentAsync(db, 23 * 60);

        for (var i = 0; i < 3; i++) await GenerateAsync(db, Alice);

        CollectionAssert.AreEqual(new[] { $"APPT-24-{id}" }, await KeysAsync(db, Alice));
    }

    // C.4 literally: Start - now <= 24 h and <= 1 h, edges included.
    [TestMethod]
    [DataRow(1440.0, "24")]
    [DataRow(1441.0, "")]
    [DataRow(60.0, "24,1")]
    [DataRow(61.0, "24")]
    [DataRow(30.0, "24,1")]
    public async Task GivenApprovedAppointment_WhenGeneratedThreeTimes_ThenKeysFollowTheTwentyFourAndOneHourRules(
        double minutes, string expected)
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        var id = await AddAppointmentAsync(db, minutes);

        for (var i = 0; i < 3; i++) await GenerateAsync(db, Alice);

        var want = expected.Length == 0 ? [] : expected.Split(',').Select(h => $"APPT-{h}-{id}").Order().ToList();
        CollectionAssert.AreEqual(want, (await KeysAsync(db, Alice)).Cast<string>().ToList());
    }

    // BR-10: only future items, only Approved ones.
    [TestMethod]
    [DataRow(0.0, AppointmentStatus.Approved)]
    [DataRow(-30.0, AppointmentStatus.Approved)]
    [DataRow(30.0, AppointmentStatus.Pending)]
    [DataRow(30.0, AppointmentStatus.Rejected)]
    [DataRow(30.0, AppointmentStatus.Cancelled)]
    [DataRow(30.0, AppointmentStatus.Completed)]
    public async Task GivenPastOrNotApprovedAppointment_WhenGenerated_ThenNothingIsCreated(
        double minutes, AppointmentStatus status)
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        await AddAppointmentAsync(db, minutes, status);

        await GenerateAsync(db, Alice);

        Assert.IsEmpty(await RowsAsync(db, Alice));
    }

    [TestMethod]
    public async Task GivenTrainerIsProvider_WhenGenerated_ThenTrainerGetsAReminderAndAnUnrelatedUserDoesNot()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        await AddUserAsync(db, Trainer);
        await AddUserAsync(db, Bob);
        var id = await AddAppointmentAsync(db, 23 * 60);

        await GenerateAsync(db, Trainer);
        await GenerateAsync(db, Bob);

        CollectionAssert.AreEqual(new[] { $"APPT-24-{id}" }, await KeysAsync(db, Trainer));
        Assert.IsEmpty(await RowsAsync(db, Bob));
    }

    // REQ-FUNC-8.5: a switched-off type creates nothing; the other types still do.
    [TestMethod]
    public async Task GivenAppointmentRemindersOff_WhenGenerated_ThenOnlyWorkoutAndMealRemindersAppear()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice, appointment: false);
        await AddAppointmentAsync(db, 23 * 60);
        var workout = await AddWorkoutItemAsync(db, Today.DayOfWeek);
        var meals = await AddMealItemsAsync(db, 1);

        await GenerateAsync(db, Alice);

        var keys = (await KeysAsync(db, Alice)).Cast<string>().ToList();
        CollectionAssert.AreEquivalent(
            new[] { $"WORKOUT-{workout}-{Today:yyyy-MM-dd}", $"MEAL-{meals[0]}-{Today:yyyy-MM-dd}" }, keys);
    }

    [TestMethod]
    public async Task GivenApprovedAppointment_WhenGenerated_ThenTypeRelatedFieldsAndLocalTimeMessageAreSet()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        var id = await AddAppointmentAsync(db, 23 * 60);

        await GenerateAsync(db, Alice);

        var row = (await RowsAsync(db, Alice)).Single();
        Assert.AreEqual(NotificationType.AppointmentReminder, row.Type);
        Assert.AreEqual("Appointment", row.RelatedType);
        Assert.AreEqual(id, row.RelatedId);
        var start = Now.AddHours(23);
        StringAssert.Contains(row.Message, $"{start:dd MMM yyyy} at {start:HH:mm}");
        Assert.DoesNotContain("in 24 hours", row.Message);
        Assert.DoesNotContain("in 1 hour", row.Message);
    }

    [TestMethod]
    public async Task GivenAppointmentUnderOneHour_WhenGenerated_ThenTheOneHourReminderUsesDifferentWording()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        var id = await AddAppointmentAsync(db, 30);

        await GenerateAsync(db, Alice);

        var rows = await RowsAsync(db, Alice);
        var soon = rows.Single(r => r.ReminderKey == $"APPT-1-{id}").Message;
        var day = rows.Single(r => r.ReminderKey == $"APPT-24-{id}").Message;
        StringAssert.StartsWith(soon, "Starting soon:");
        Assert.AreNotEqual(day, soon);
    }

    // ---- Workouts ----

    [TestMethod]
    public async Task GivenActiveUnloggedItemToday_WhenGeneratedThreeTimes_ThenOneWorkoutReminderWithDetails()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        var item = await AddWorkoutItemAsync(db, Today.DayOfWeek);

        for (var i = 0; i < 3; i++) await GenerateAsync(db, Alice);

        var row = (await RowsAsync(db, Alice)).Single();
        Assert.AreEqual($"WORKOUT-{item}-{Today:yyyy-MM-dd}", row.ReminderKey);
        Assert.AreEqual(NotificationType.WorkoutReminder, row.Type);
        Assert.AreEqual("WorkoutPlanItem", row.RelatedType);
        Assert.AreEqual(item, row.RelatedId);
        Assert.AreEqual("Today's workout: Squats (Leg day plan).", row.Message);
    }

    [TestMethod]
    public async Task GivenTheItemWasAlreadyLoggedToday_WhenGenerated_ThenNoWorkoutReminder()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        var item = await AddWorkoutItemAsync(db, Today.DayOfWeek);
        db.WorkoutLogs.Add(new WorkoutLog
        {
            ClientId = Alice, WorkoutPlanItemId = item, ExerciseName = "Squats", LogDate = Today,
            DurationMinutes = 30, CaloriesBurned = 100
        });
        await db.SaveChangesAsync();

        await GenerateAsync(db, Alice);

        Assert.IsEmpty(await RowsAsync(db, Alice));
    }

    [TestMethod]
    public async Task GivenAYesterdayLogOnly_WhenGenerated_ThenTheWorkoutReminderStillAppears()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        var item = await AddWorkoutItemAsync(db, Today.DayOfWeek);
        db.WorkoutLogs.Add(new WorkoutLog
        {
            ClientId = Alice, WorkoutPlanItemId = item, ExerciseName = "Squats", LogDate = Today.AddDays(-1),
            DurationMinutes = 30, CaloriesBurned = 100
        });
        await db.SaveChangesAsync();

        await GenerateAsync(db, Alice);

        Assert.HasCount(1, await RowsAsync(db, Alice));
    }

    [TestMethod]
    public async Task GivenItemsThatAreNotDueToday_WhenGenerated_ThenNoWorkoutReminder()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        await AddWorkoutItemAsync(db, Today.AddDays(1).DayOfWeek);                                 // other weekday
        await AddWorkoutItemAsync(db, Today.DayOfWeek, active: false);                              // inactive plan
        await AddWorkoutItemAsync(db, Today.DayOfWeek, start: Today.AddDays(1), end: Today.AddDays(9));  // not started
        await AddWorkoutItemAsync(db, Today.DayOfWeek, start: Today.AddDays(-9), end: Today.AddDays(-1)); // ended

        await GenerateAsync(db, Alice);

        Assert.IsEmpty(await RowsAsync(db, Alice));
    }

    [TestMethod]
    public async Task GivenWorkoutRemindersOff_WhenGenerated_ThenNoWorkoutReminder()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice, workout: false);
        await AddWorkoutItemAsync(db, Today.DayOfWeek);

        await GenerateAsync(db, Alice);

        Assert.IsEmpty(await RowsAsync(db, Alice));
    }

    [TestMethod]
    public async Task GivenANewDay_WhenGenerated_ThenANewKeyIsCreatedAndYesterdaysRowIsUntouched()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        var item = await AddWorkoutItemAsync(db, Today.DayOfWeek);
        var meals = await AddMealItemsAsync(db, 1);
        var nextWeek = Now.AddDays(7);   // same weekday, so the workout item is due again

        await GenerateAsync(db, Alice);
        var before = await RowsAsync(db, Alice);
        await GenerateAsync(db, Alice, nextWeek);

        var after = await RowsAsync(db, Alice);
        Assert.HasCount(4, after);
        var nextDate = DateOnly.FromDateTime(nextWeek);
        Assert.IsTrue(after.Any(n => n.ReminderKey == $"WORKOUT-{item}-{nextDate:yyyy-MM-dd}"));
        Assert.IsTrue(after.Any(n => n.ReminderKey == $"MEAL-{meals[0]}-{nextDate:yyyy-MM-dd}"));
        foreach (var old in before)
        {
            Assert.IsTrue(after.Any(n => n.Id == old.Id && n.ReminderKey == old.ReminderKey && n.Message == old.Message));
        }
    }

    // ---- Meals ----

    [TestMethod]
    public async Task GivenActiveDietPlanWithThreeItems_WhenGeneratedThreeTimes_ThenThreeMealRemindersExist()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        var items = await AddMealItemsAsync(db, 3);

        for (var i = 0; i < 3; i++) await GenerateAsync(db, Alice);

        var rows = await RowsAsync(db, Alice);
        Assert.HasCount(3, rows);
        CollectionAssert.AreEquivalent(
            items.Select(id => $"MEAL-{id}-{Today:yyyy-MM-dd}").ToList(), rows.Select(r => r.ReminderKey).ToList());
        Assert.IsTrue(rows.All(r => r.Type == NotificationType.MealReminder && r.RelatedType == "DietPlanItem"));
        Assert.IsTrue(rows.Any(r => r.Message == "Today's meal: Breakfast - Grilled chicken salad."));
    }

    [TestMethod]
    public async Task GivenInactiveOrOutOfRangeDietPlans_WhenGenerated_ThenNoMealReminder()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        await AddMealItemsAsync(db, 2, active: false);
        await AddMealItemsAsync(db, 2, start: Today.AddDays(1), end: Today.AddDays(9));
        await AddMealItemsAsync(db, 2, start: Today.AddDays(-9), end: Today.AddDays(-1));

        await GenerateAsync(db, Alice);

        Assert.IsEmpty(await RowsAsync(db, Alice));
    }

    // SRS scenario for REQ-FUNC-8.5.
    [TestMethod]
    public async Task GivenMealRemindersOff_WhenGenerated_ThenNoMealReminderButOthersAreCreated()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice, meal: false);
        await AddMealItemsAsync(db, 3);
        await AddWorkoutItemAsync(db, Today.DayOfWeek);
        var appt = await AddAppointmentAsync(db, 23 * 60);

        await GenerateAsync(db, Alice);

        var rows = await RowsAsync(db, Alice);
        Assert.IsFalse(rows.Any(r => r.Type == NotificationType.MealReminder));
        Assert.IsTrue(rows.Any(r => r.ReminderKey == $"APPT-24-{appt}"));
        Assert.IsTrue(rows.Any(r => r.Type == NotificationType.WorkoutReminder));
    }

    // ---- Robustness and data ----

    [TestMethod]
    public async Task GivenUnknownUserOrAllFlagsOff_WhenGenerated_ThenNothingIsCreatedAndNothingThrows()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice, workout: false, meal: false, appointment: false);
        await AddAppointmentAsync(db, 23 * 60);
        await AddWorkoutItemAsync(db, Today.DayOfWeek);
        await AddMealItemsAsync(db, 2);

        await GenerateAsync(db, "nobody");
        await GenerateAsync(db, Alice);

        Assert.AreEqual(0, await db.Notifications.CountAsync());
    }

    // An ApplicationDbContext that cannot save one particular reminder key.
    private sealed class FailingContext(DbContextOptions<ApplicationDbContext> options, string failingKey)
        : ApplicationDbContext(options)
    {
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (ChangeTracker.Entries<Notification>().Any(e => e.State == EntityState.Added && e.Entity.ReminderKey == failingKey))
            {
                throw new DbUpdateException("boom");
            }

            return base.SaveChangesAsync(cancellationToken);
        }
    }

    [TestMethod]
    public async Task GivenOneReminderFailsToSave_WhenGenerated_ThenTheOthersAreStillCreatedAndNothingThrows()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("HealthTrack_ReminderFail_" + Guid.NewGuid()).Options;
        using var seed = new ApplicationDbContext(options);
        await AddUserAsync(seed, Alice);
        var items = await AddMealItemsAsync(seed, 3);

        using var db = new FailingContext(options, $"MEAL-{items[0]}-{Today:yyyy-MM-dd}");
        await GenerateAsync(db, Alice);

        var keys = (await KeysAsync(seed, Alice)).Cast<string>().ToList();
        CollectionAssert.AreEquivalent(
            items.Skip(1).Select(id => $"MEAL-{id}-{Today:yyyy-MM-dd}").ToList(), keys);
    }

    [TestMethod]
    public async Task GivenTwoUsersWithOwnItems_WhenGenerated_ThenEachSeesOnlyTheirOwnReminders()
    {
        using var db = NewContext();
        await AddUserAsync(db, Alice);
        await AddUserAsync(db, Bob);
        var aliceMeals = await AddMealItemsAsync(db, 1, client: Alice);
        var bobWorkout = await AddWorkoutItemAsync(db, Today.DayOfWeek, client: Bob);

        await GenerateAsync(db, Alice);
        await GenerateAsync(db, Bob);

        CollectionAssert.AreEqual(new[] { $"MEAL-{aliceMeals[0]}-{Today:yyyy-MM-dd}" }, await KeysAsync(db, Alice));
        CollectionAssert.AreEqual(new[] { $"WORKOUT-{bobWorkout}-{Today:yyyy-MM-dd}" }, await KeysAsync(db, Bob));
    }
}
