using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Services;

/// <summary>Fixed clock; the local zone is UTC so "today" is the same wherever the tests run.</summary>
internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

/// <summary>
/// ProgressService queries against a throwaway LocalDB database (HealthTrack_Tests_&lt;guid&gt;), with today fixed to
/// Wednesday 2026-11-04. Inconclusive when LocalDB cannot be reached.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class ProgressServiceQueryTests
{
    private const string Server = "Server=(localdb)\\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=15";
    private static readonly DateOnly Today = new(2026, 11, 4);
    private static readonly DateOnly PeriodStart = new(2026, 10, 26); // a Monday

    private string _connectionString = string.Empty;
    private bool _created;
    private string _client = string.Empty;
    private string _other = string.Empty;
    private string _trainer = string.Empty;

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
        using var context = NewContext();
        context.Database.EnsureCreated();

        _client = AddUser(context, "client");
        _other = AddUser(context, "other");
        _trainer = AddUser(context, "trainer");
    }

    [TestCleanup]
    public void DropDatabase()
    {
        if (_created)
        {
            using var context = NewContext();
            context.Database.EnsureDeleted();
        }
    }

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(_connectionString).Options);

    private static ProgressService NewService(ApplicationDbContext context, DateOnly? today = null) =>
        new(context, new FixedTimeProvider(new DateTimeOffset((today ?? Today).ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero)));

    private static string AddUser(ApplicationDbContext context, string name)
    {
        var user = ValidUser();
        user.UserName = name;
        user.Email = $"{name}@example.com";
        context.Users.Add(user);
        context.SaveChanges();
        return user.Id;
    }

    private static HealthMeasurement Measurement(string clientId, DateOnly date, decimal weight = 70m, decimal height = 175m) =>
        new() { ClientId = clientId, MeasuredOn = date, WeightKg = weight, HeightCm = height };

    private static WorkoutLog Workout(string clientId, DateOnly date, int calories, int? itemId = null) =>
        new() { ClientId = clientId, ExerciseName = "Run", LogDate = date, DurationMinutes = 30, CaloriesBurned = calories, WorkoutPlanItemId = itemId };

    private static MealLog Meal(string clientId, DateOnly date, int calories, int? itemId = null) =>
        new() { ClientId = clientId, MealType = MealType.Lunch, Description = "Meal", LogDate = date, Calories = calories, DietPlanItemId = itemId };

    private void Seed(params object[] entities)
    {
        using var context = NewContext();
        context.AddRange(entities);
        context.SaveChanges();
    }

    private DietPlan Diet(string clientId, DateOnly start, DateOnly end, int target, bool active = true, int items = 0)
    {
        var plan = new DietPlan { TrainerId = _trainer, ClientId = clientId, Title = "Plan", DailyCalorieTarget = target, StartDate = start, EndDate = end, IsActive = active };
        for (var i = 0; i < items; i++)
        {
            plan.Items.Add(new DietPlanItem { MealType = MealType.Lunch, Description = $"Item {i}", Calories = 500 });
        }

        return plan;
    }

    private WorkoutPlan Workouts(string clientId, DateOnly start, DateOnly end, bool active, params DayOfWeek[] days)
    {
        var plan = new WorkoutPlan { TrainerId = _trainer, ClientId = clientId, Title = "Plan", StartDate = start, EndDate = end, IsActive = active };
        foreach (var day in days)
        {
            plan.Items.Add(new WorkoutPlanItem { DayOfWeek = day, ExerciseName = "Run" });
        }

        return plan;
    }

    // ---------- B2 weight trend ----------

    [TestMethod]
    public async Task GetWeightTrend_90Days_ReturnsOnlyLast90DaysInDateOrder()
    {
        var rows = new[] { -120, -100, -91, -90, -60, -1, 0 }.Reverse().Select(d => (object)Measurement(_client, Today.AddDays(d), 80 + d / 10m)).ToArray();
        Seed(rows);
        using var context = NewContext();

        var trend = await NewService(context).GetWeightTrendAsync(_client, 90);

        CollectionAssert.AreEqual(
            new[] { Today.AddDays(-90), Today.AddDays(-60), Today.AddDays(-1), Today }.Select(d => d.ToString("yyyy-MM-dd")).ToArray(),
            trend.Select(t => t.Date).ToArray());
    }

    [TestMethod]
    public async Task GetWeightTrend_OtherClientsRowsAndFutureRows_AreNotReturned()
    {
        Seed(Measurement(_other, Today.AddDays(-2)), Measurement(_client, Today.AddDays(1)), Measurement(_client, Today.AddDays(-2)));
        using var context = NewContext();

        var trend = await NewService(context).GetWeightTrendAsync(_client, 30);

        Assert.HasCount(1, trend);
    }

    [TestMethod]
    public async Task GetWeightTrend_NoRows_ReturnsEmptyList()
    {
        using var context = NewContext();

        var trend = await NewService(context).GetWeightTrendAsync(_client, 30);

        Assert.IsNotNull(trend);
        Assert.IsEmpty(trend);
    }

    [TestMethod]
    [DataRow(45)]
    [DataRow(0)]
    [DataRow(-1)]
    public async Task GetWeightTrend_DaysNot30_90Or365_Throws(int days)
    {
        using var context = NewContext();

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => NewService(context).GetWeightTrendAsync(_client, days));
    }

    [TestMethod]
    [DataRow(30)]
    [DataRow(90)]
    [DataRow(365)]
    public async Task GetWeightTrend_AllowedRanges_Succeed(int days)
    {
        using var context = NewContext();

        Assert.IsEmpty(await NewService(context).GetWeightTrendAsync(_client, days));
    }

    [TestMethod]
    public async Task GetWeightTrend_PointCarriesBmiAndCategoryFromItsOwnHeight()
    {
        // Two measurements on one day are both returned; each uses its own height, not the profile height (170).
        Seed(Measurement(_client, Today.AddDays(-3), 70m, 175m), Measurement(_client, Today.AddDays(-3), 95m, 165m));
        using var context = NewContext();

        var trend = await NewService(context).GetWeightTrendAsync(_client, 30);

        Assert.HasCount(2, trend);
        Assert.AreEqual(22.9m, trend[0].Bmi);
        Assert.AreEqual("Normal", trend[0].Category);
        Assert.AreEqual(34.9m, trend[1].Bmi);
        Assert.AreEqual("Obese", trend[1].Category);
    }

    // ---------- B3 current BMI ----------

    [TestMethod]
    public async Task GetCurrentBmi_70kgAt175cm_Is22Point9Normal()
    {
        Seed(Measurement(_client, Today.AddDays(-1), 70m, 175m));
        using var context = NewContext();

        var current = await NewService(context).GetCurrentBmiAsync(_client);

        Assert.IsNotNull(current);
        Assert.AreEqual(22.9m, current.Bmi);
        Assert.AreEqual("Normal", current.Category);
        Assert.AreEqual(70m, current.WeightKg);
        Assert.AreEqual(175m, current.HeightCm);
        Assert.AreEqual(Today.AddDays(-1), current.MeasuredOn);
    }

    [TestMethod]
    public async Task GetCurrentBmi_NewestWinsEvenWhenOlderThan30Days()
    {
        Seed(Measurement(_client, Today.AddDays(-200), 90m), Measurement(_client, Today.AddDays(-45), 60m), Measurement(_other, Today, 120m));
        using var context = NewContext();

        var current = await NewService(context).GetCurrentBmiAsync(_client);

        Assert.IsNotNull(current);
        Assert.AreEqual(60m, current.WeightKg);
    }

    [TestMethod]
    public async Task GetCurrentBmi_NoMeasurement_ReturnsNull()
    {
        Seed(Measurement(_other, Today));
        using var context = NewContext();

        Assert.IsNull(await NewService(context).GetCurrentBmiAsync(_client));
    }

    // ---------- B4 weekly calories ----------

    [TestMethod]
    public async Task GetWeeklyCalories_TwoLogsInOneWeek_Sum500()
    {
        Seed(Workout(_client, new DateOnly(2026, 11, 2), 200), Workout(_client, new DateOnly(2026, 11, 3), 300));
        using var context = NewContext();

        var weeks = await NewService(context).GetWeeklyCaloriesAsync(_client);

        Assert.AreEqual(500, weeks.Single(w => w.WeekStart == new DateOnly(2026, 11, 2)).TotalCaloriesBurned);
        Assert.AreEqual(500, weeks.Sum(w => w.TotalCaloriesBurned));
    }

    [TestMethod]
    public async Task GetWeeklyCalories_DifferentWeeks_StaySeparateAndOrderedByDate()
    {
        Seed(Workout(_client, new DateOnly(2026, 11, 3), 400), Workout(_client, new DateOnly(2026, 10, 27), 100));
        using var context = NewContext();

        var weeks = await NewService(context).GetWeeklyCaloriesAsync(_client);

        Assert.HasCount(8, weeks); // zero-filled, continuous
        CollectionAssert.AreEqual(weeks.OrderBy(w => w.WeekStart).Select(w => w.WeekStart).ToList(), weeks.Select(w => w.WeekStart).ToList());
        Assert.AreEqual(new DateOnly(2026, 9, 14), weeks[0].WeekStart);
        Assert.AreEqual(0, weeks[5].TotalCaloriesBurned);
        Assert.AreEqual(100, weeks[6].TotalCaloriesBurned);
        Assert.AreEqual(400, weeks[7].TotalCaloriesBurned);
        Assert.AreEqual("26 Oct", weeks[6].WeekLabel);
        Assert.AreEqual("02 Nov", weeks[7].WeekLabel);
    }

    [TestMethod]
    public async Task GetWeeklyCalories_SundayBelongsToPreviousMondayAndMondayStartsNewWeek()
    {
        Seed(Workout(_client, new DateOnly(2026, 11, 1), 100), Workout(_client, new DateOnly(2026, 11, 2), 200));
        using var context = NewContext();

        var weeks = await NewService(context).GetWeeklyCaloriesAsync(_client);

        Assert.AreEqual(100, weeks.Single(w => w.WeekStart == new DateOnly(2026, 10, 26)).TotalCaloriesBurned);
        Assert.AreEqual(200, weeks.Single(w => w.WeekStart == new DateOnly(2026, 11, 2)).TotalCaloriesBurned);
    }

    [TestMethod]
    public async Task GetWeeklyCalories_WindowSpanningNewYear_StaysChronological()
    {
        Seed(Workout(_client, new DateOnly(2026, 12, 30), 150), Workout(_client, new DateOnly(2027, 1, 5), 250));
        using var context = NewContext();

        var weeks = await NewService(context, new DateOnly(2027, 1, 6)).GetWeeklyCaloriesAsync(_client, 3);

        CollectionAssert.AreEqual(
            new[] { new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 4) },
            weeks.Select(w => w.WeekStart).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 150, 250 }, weeks.Select(w => w.TotalCaloriesBurned).ToArray());
        CollectionAssert.AreEqual(new[] { "21 Dec", "28 Dec", "04 Jan" }, weeks.Select(w => w.WeekLabel).ToArray());
    }

    [TestMethod]
    public async Task GetWeeklyCalories_NoLogsInWindow_ReturnsEmptyList()
    {
        using var context = NewContext();

        Assert.IsEmpty(await NewService(context).GetWeeklyCaloriesAsync(_client));
    }

    [TestMethod]
    public async Task GetWeeklyCalories_OtherClientsLogsOlderLogsAndFutureLogs_AreIgnored()
    {
        Seed(Workout(_other, new DateOnly(2026, 11, 3), 900), Workout(_client, new DateOnly(2026, 9, 13), 700), Workout(_client, Today.AddDays(1), 600));
        using var context = NewContext();

        Assert.IsEmpty(await NewService(context).GetWeeklyCaloriesAsync(_client));
    }

    [TestMethod]
    public async Task GetWeeklyCalories_LogDatedToday_IsIncluded()
    {
        Seed(Workout(_client, Today, 250));
        using var context = NewContext();

        var weeks = await NewService(context).GetWeeklyCaloriesAsync(_client);

        Assert.AreEqual(250, weeks[^1].TotalCaloriesBurned);
    }

    // ---------- B5 daily calories ----------

    [TestMethod]
    public async Task GetDailyCalories_SumsConsumedPerDayAndReturnsEveryDayOfWindow()
    {
        Seed(Meal(_client, Today.AddDays(-1), 500), Meal(_client, Today.AddDays(-1), 700), Meal(_client, Today, 300));
        using var context = NewContext();

        var rows = await NewService(context).GetDailyCalorieComparisonAsync(_client);

        Assert.HasCount(14, rows);
        Assert.AreEqual(Today.AddDays(-13).ToString("yyyy-MM-dd"), rows[0].Date);
        Assert.AreEqual(Today.ToString("yyyy-MM-dd"), rows[^1].Date);
        Assert.AreEqual(1200, rows.Single(r => r.Date == Today.AddDays(-1).ToString("yyyy-MM-dd")).CaloriesConsumed);
        Assert.AreEqual(300, rows[^1].CaloriesConsumed);
        Assert.AreEqual(0, rows[0].CaloriesConsumed);
    }

    [TestMethod]
    public async Task GetDailyCalories_PlanCoversSomeDays_TargetOnlyThoseDays()
    {
        Seed(Meal(_client, Today, 100), Diet(_client, Today.AddDays(-4), Today.AddDays(-2), 1800));
        using var context = NewContext();

        var rows = await NewService(context).GetDailyCalorieComparisonAsync(_client);

        foreach (var row in rows)
        {
            var date = DateOnly.Parse(row.Date);
            var covered = date >= Today.AddDays(-4) && date <= Today.AddDays(-2);
            Assert.AreEqual(covered ? 1800 : null, row.CalorieTarget, row.Date);
        }
    }

    [TestMethod]
    public async Task GetDailyCalories_TwoPlansCoverADay_ActiveWins()
    {
        Seed(Meal(_client, Today, 100), Diet(_client, Today.AddDays(-10), Today.AddDays(10), 2000), Diet(_client, Today.AddDays(-2), Today.AddDays(10), 1000, active: false));
        using var context = NewContext();

        var rows = await NewService(context).GetDailyCalorieComparisonAsync(_client);

        Assert.AreEqual(2000, rows[^1].CalorieTarget); // the inactive plan started later but loses to the active one
    }

    [TestMethod]
    public async Task GetDailyCalories_TwoActivePlansCoverADay_LatestStartWins()
    {
        Seed(Meal(_client, Today, 100), Diet(_client, Today.AddDays(-10), Today.AddDays(10), 2000), Diet(_client, Today.AddDays(-1), Today.AddDays(10), 1700));
        using var context = NewContext();

        var rows = await NewService(context).GetDailyCalorieComparisonAsync(_client);

        Assert.AreEqual(1700, rows[^1].CalorieTarget);
        Assert.AreEqual(2000, rows[^3].CalorieTarget);
    }

    [TestMethod]
    public async Task GetDailyCalories_NoPlan_TargetIsNullNeverTwoThousand()
    {
        Seed(Meal(_client, Today, 100));
        using var context = NewContext();

        var rows = await NewService(context).GetDailyCalorieComparisonAsync(_client);

        Assert.IsTrue(rows.All(r => r.CalorieTarget is null));
    }

    [TestMethod]
    public async Task GetDailyCalories_NoMealsInWindow_ReturnsEmptyListEvenWithAPlan()
    {
        Seed(Diet(_client, Today.AddDays(-10), Today.AddDays(10), 2000), Meal(_other, Today, 400), Meal(_client, Today.AddDays(-20), 400));
        using var context = NewContext();

        Assert.IsEmpty(await NewService(context).GetDailyCalorieComparisonAsync(_client));
    }

    [TestMethod]
    public async Task GetDailyCalories_OtherClientsMealsAndPlans_AreIgnored()
    {
        Seed(Meal(_client, Today, 100), Meal(_other, Today, 900), Diet(_other, Today.AddDays(-10), Today.AddDays(10), 3000));
        using var context = NewContext();

        var rows = await NewService(context).GetDailyCalorieComparisonAsync(_client);

        Assert.AreEqual(100, rows[^1].CaloriesConsumed);
        Assert.IsNull(rows[^1].CalorieTarget);
    }

    // ---------- B6 adherence ----------

    private async Task<AdherenceResult> AdherenceAsync(DateOnly? to = null)
    {
        using var context = NewContext();
        return await NewService(context).GetAdherenceAsync(_client, PeriodStart, to ?? Today);
    }

    // Plan from the period start to 30 Nov with a Monday item and a Wednesday item.
    private (int Monday, int Wednesday) SeedWorkoutPlan(string clientId, bool active = true)
    {
        var plan = Workouts(clientId, PeriodStart, new DateOnly(2026, 11, 30), active, DayOfWeek.Monday, DayOfWeek.Wednesday);
        Seed(plan);
        return (plan.Items.First(i => i.DayOfWeek == DayOfWeek.Monday).Id, plan.Items.First(i => i.DayOfWeek == DayOfWeek.Wednesday).Id);
    }

    [TestMethod]
    public async Task GetAdherence_4Scheduled3Done_Is75Percent()
    {
        var (monday, wednesday) = SeedWorkoutPlan(_client);
        Seed(Workout(_client, new DateOnly(2026, 10, 26), 100, monday), Workout(_client, new DateOnly(2026, 11, 2), 100, monday), Workout(_client, new DateOnly(2026, 10, 28), 100, wednesday));

        var result = await AdherenceAsync();

        Assert.AreEqual(4, result.Scheduled);
        Assert.AreEqual(3, result.Done);
        Assert.AreEqual(75, result.Percentage);
        Assert.AreEqual("75%", result.Display);
    }

    [TestMethod]
    public async Task GetAdherence_NothingScheduled_IsNoPlanNotZeroPercent()
    {
        var result = await AdherenceAsync();

        Assert.AreEqual(0, result.Scheduled);
        Assert.IsNull(result.Percentage);
        Assert.AreEqual("No plan", result.Display);
    }

    [TestMethod]
    public async Task GetAdherence_ArchivedPlanInsidePeriod_Counts()
    {
        SeedWorkoutPlan(_client, active: false);

        var result = await AdherenceAsync();

        Assert.AreEqual(4, result.Scheduled);
        Assert.AreEqual(0, result.Done);
        Assert.AreEqual("0%", result.Display);
    }

    [TestMethod]
    public async Task GetAdherence_FutureDatesAreNotScheduled()
    {
        SeedWorkoutPlan(_client);

        var result = await AdherenceAsync(to: new DateOnly(2026, 11, 30));

        Assert.AreEqual(4, result.Scheduled); // Mon 26 Oct, Wed 28 Oct, Mon 2 Nov, Wed 4 Nov; nothing after today
    }

    [TestMethod]
    public async Task GetAdherence_TwoLogsOnOneOccurrence_CountOnce()
    {
        var (monday, _) = SeedWorkoutPlan(_client);
        Seed(Workout(_client, new DateOnly(2026, 10, 26), 100, monday), Workout(_client, new DateOnly(2026, 10, 26), 150, monday));

        var result = await AdherenceAsync();

        Assert.AreEqual(1, result.Done);
        Assert.AreEqual(25, result.Percentage);
    }

    [TestMethod]
    public async Task GetAdherence_LogLinkedOnADifferentDate_DoesNotCount()
    {
        var (monday, _) = SeedWorkoutPlan(_client);
        Seed(Workout(_client, new DateOnly(2026, 10, 27), 100, monday)); // a Tuesday

        var result = await AdherenceAsync();

        Assert.AreEqual(0, result.Done);
    }

    [TestMethod]
    public async Task GetAdherence_PlanOnlyPartlyInsidePeriod_UsesTheOverlap()
    {
        Seed(Workouts(_client, new DateOnly(2026, 11, 3), new DateOnly(2026, 12, 31), true, DayOfWeek.Monday, DayOfWeek.Wednesday));

        var result = await AdherenceAsync();

        Assert.AreEqual(1, result.Scheduled); // only Wed 4 Nov is inside plan dates, period and today
    }

    [TestMethod]
    public async Task GetAdherence_DietItemsCountEveryDay()
    {
        var plan = Diet(_client, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 30), 2000, items: 2);
        Seed(plan);
        var first = plan.Items.ElementAt(0).Id;
        var second = plan.Items.ElementAt(1).Id;
        Seed(Meal(_client, new DateOnly(2026, 11, 2), 300, first), Meal(_client, new DateOnly(2026, 11, 3), 300, first), Meal(_client, new DateOnly(2026, 11, 2), 300, second));

        var result = await AdherenceAsync();

        Assert.AreEqual(6, result.Scheduled); // 2 items x 3 days (2, 3 and 4 Nov)
        Assert.AreEqual(3, result.Done);
        Assert.AreEqual("50%", result.Display);
    }

    [TestMethod]
    public async Task GetAdherence_OtherClientsPlansAndLogs_AreIgnored()
    {
        var (otherMonday, _) = SeedWorkoutPlan(_other);
        Seed(Workout(_other, new DateOnly(2026, 10, 26), 100, otherMonday));

        Assert.AreEqual("No plan", (await AdherenceAsync()).Display);

        // A log of the other client that points at this client's item never counts for this client.
        var (ownMonday, _) = SeedWorkoutPlan(_client);
        Seed(Workout(_other, new DateOnly(2026, 10, 26), 100, ownMonday));

        Assert.AreEqual(0, (await AdherenceAsync()).Done);
    }

    [TestMethod]
    public async Task GetAdherence_OneOfEightDone_RoundsHalfAwayFromZeroTo13Percent()
    {
        // Five weekday items give 8 occurrences up to today (Mon 2, Tue 2, Wed 2, Thu 1, Fri 1); 1 of 8 is 12.5 percent.
        var plan = Workouts(_client, PeriodStart, new DateOnly(2026, 11, 30), true,
            DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday);
        Seed(plan);
        Seed(Workout(_client, new DateOnly(2026, 10, 26), 100, plan.Items.First(i => i.DayOfWeek == DayOfWeek.Monday).Id));

        var result = await AdherenceAsync();

        Assert.AreEqual(8, result.Scheduled);
        Assert.AreEqual(1, result.Done);
        Assert.AreEqual(13, result.Percentage);
        Assert.AreEqual("13%", result.Display);
    }

    [TestMethod]
    public async Task GetAdherence_FromAfterTo_Throws()
    {
        using var context = NewContext();

        await Assert.ThrowsAsync<ArgumentException>(() => NewService(context).GetAdherenceAsync(_client, Today, Today.AddDays(-1)));
    }
}
