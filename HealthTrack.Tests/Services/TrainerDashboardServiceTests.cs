using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;

namespace HealthTrack.Tests.Services;

/// <summary>
/// DashboardService.GetTrainerAsync against a throwaway LocalDB database (REQ-FUNC-3.1, 3.6, BR-03, Appendix C.3).
/// The clock is fixed to Wednesday 2026-11-04 12:00 UTC (local zone UTC), so the 7-day window is 2026-10-29 to 2026-11-04.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class TrainerDashboardServiceTests : AdminUserServiceTestBase
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 11, 4);

    private string _trainer = string.Empty;

    [TestInitialize]
    public void CreateTrainer() => _trainer = AddUser("Tess Trainer", AppRoles.Trainer);

    private async Task<TrainerDashboardViewModel> LoadAsync(string? trainerId = null)
    {
        using var db = Context();
        return (await ClientDashboardServiceTests.Dashboard(db, trainerId ?? _trainer, AppRoles.Trainer).GetTrainerAsync())!;
    }

    private void Seed(params object[] entities)
    {
        using var db = Context();
        db.AddRange(entities);
        db.SaveChanges();
    }

    private string Client(string name, bool active = true, string? trainer = null) =>
        AddUser(name, AppRoles.Client, active: active, trainerId: trainer ?? _trainer);

    // An active workout plan covering the whole window, with one item on each given date's weekday.
    private WorkoutPlan Plan(string client, string title = "Strength", bool active = true, int endInDays = 30, params DateOnly[] itemDays)
    {
        var plan = new WorkoutPlan { TrainerId = _trainer, ClientId = client, Title = title, IsActive = active, StartDate = Today.AddDays(-30), EndDate = Today.AddDays(endInDays) };
        foreach (var day in itemDays) plan.Items.Add(new WorkoutPlanItem { DayOfWeek = day.DayOfWeek, ExerciseName = $"Move {day:MMdd}" });
        return plan;
    }

    private static WorkoutLog LinkedLog(string client, WorkoutPlan plan, DateOnly day) => new()
    {
        ClientId = client, ExerciseName = "Run", LogDate = day, DurationMinutes = 20, CaloriesBurned = 100,
        WorkoutPlanItemId = plan.Items.Single(i => i.DayOfWeek == day.DayOfWeek).Id
    };

    private static Appointment Appt(string client, string provider, int hoursFromNow, AppointmentStatus status = AppointmentStatus.Pending, int minutes = 60) => new()
    {
        ClientId = client, ProviderId = provider, ReasonEnc = "enc-reason", Status = status,
        StartUtc = Now.UtcDateTime.AddHours(hoursFromNow), EndUtc = Now.UtcDateTime.AddHours(hoursFromNow).AddMinutes(minutes)
    };

    // ---- adherence (Appendix C.3) ----

    // Gherkin: 4 planned items in 7 days, 3 logged with links: 75 percent.
    [TestMethod]
    public async Task Adherence_4PlannedItemsAnd3LinkedLogs_Is75Percent()
    {
        var client = Client("Alice Client");
        var days = new[] { Today.AddDays(-5), Today.AddDays(-2), Today.AddDays(-1), Today };
        var plan = Plan(client, itemDays: days);
        Seed(plan);
        Seed(LinkedLog(client, plan, days[0]), LinkedLog(client, plan, days[1]), LinkedLog(client, plan, days[2]));

        var row = (await LoadAsync()).Clients.Single();

        Assert.AreEqual(75, row.Adherence);
        Assert.AreEqual("75%", row.AdherenceDisplay);
        Assert.AreEqual(AdherenceLevel.NeedsNudge, row.Level);
    }

    [TestMethod]
    public async Task Adherence_AnUnlinkedLog_DoesNotCount()
    {
        var client = Client("Alice Client");
        var plan = Plan(client, itemDays: [Today]);
        Seed(plan, new WorkoutLog { ClientId = client, ExerciseName = "Run", LogDate = Today, DurationMinutes = 20, CaloriesBurned = 100 });

        var row = (await LoadAsync()).Clients.Single();

        Assert.AreEqual(0, row.Adherence);
        Assert.AreEqual(AdherenceLevel.AtRisk, row.Level);
    }

    [TestMethod]
    [DataRow(100, AdherenceLevel.OnTrack)]
    [DataRow(80, AdherenceLevel.OnTrack)]
    [DataRow(79, AdherenceLevel.NeedsNudge)]
    [DataRow(50, AdherenceLevel.NeedsNudge)]
    [DataRow(49, AdherenceLevel.AtRisk)]
    [DataRow(0, AdherenceLevel.AtRisk)]
    public void Levels_UseTheThresholds_80_And_50(int percentage, AdherenceLevel expected)
    {
        Assert.AreEqual(expected, AdherenceLevels.For(percentage));
    }

    [TestMethod]
    public void Levels_NoPlan_IsItsOwnNeutralLevel_NotAtRisk()
    {
        Assert.AreEqual(AdherenceLevel.NoPlan, AdherenceLevels.For(null));
        Assert.AreEqual("No plan", AdherenceLevels.Label(AdherenceLevel.NoPlan));
        Assert.AreNotEqual(AdherenceLevels.Label(AdherenceLevel.AtRisk), AdherenceLevels.Label(AdherenceLevel.NoPlan));
    }

    [TestMethod]
    public async Task NoPlan_IsShown_NotCountedAsAtRisk_AndLeftOutOfTheAverage()
    {
        var planned = Client("Bea Client");
        var full = Plan(planned, itemDays: [Today]);
        Seed(full);
        Seed(LinkedLog(planned, full, Today));                     // 100 percent
        var drifting = Client("Cal Client");
        Seed(Plan(drifting, itemDays: [Today]));                   // 0 percent
        Client("Dee Client");                                      // no plan at all

        var model = await LoadAsync();

        var noPlan = model.Clients.Single(c => c.Name == "Dee Client");
        Assert.IsNull(noPlan.Adherence);
        Assert.AreEqual("No plan", noPlan.AdherenceDisplay);
        Assert.AreEqual(AdherenceLevel.NoPlan, noPlan.Level);
        Assert.AreEqual(50, model.AverageAdherence);                // (100 + 0) / 2, the no-plan client is out
        Assert.AreEqual(1, model.Breakdown.OnTrack);
        Assert.AreEqual(1, model.Breakdown.AtRisk);
        Assert.AreEqual(1, model.Breakdown.NoPlan);
        CollectionAssert.AreEqual(new[] { "Cal Client" }, model.NeedsAttention.Select(c => c.Name).ToArray());
    }

    [TestMethod]
    public async Task Average_IsNull_WhenNobodyHasAPlan()
    {
        Client("Dee Client");

        var model = await LoadAsync();

        Assert.IsNull(model.AverageAdherence);
        Assert.IsEmpty(model.NeedsAttention);
    }

    [TestMethod]
    public async Task NeedsAttention_IsActiveClientsBelow60_LowestFirst()
    {
        // Three planned days: 1 of 3 logged = 33, 2 of 3 = 67 (not below 60), 0 of 3 = 0.
        var days = new[] { Today.AddDays(-2), Today.AddDays(-1), Today };
        var third = Client("Third Client"); var two = Client("Two Client"); var none = Client("None Client");
        var planThird = Plan(third, itemDays: days); var planTwo = Plan(two, itemDays: days); var planNone = Plan(none, itemDays: days);
        Seed(planThird, planTwo, planNone);
        Seed(LinkedLog(third, planThird, days[0]), LinkedLog(two, planTwo, days[0]), LinkedLog(two, planTwo, days[1]));

        var model = await LoadAsync();

        CollectionAssert.AreEqual(new[] { "None Client", "Third Client" }, model.NeedsAttention.Select(c => c.Name).ToArray());
        Assert.AreEqual(67, model.Clients.Single(c => c.Name == "Two Client").Adherence);
    }

    // ---- the table ----

    [TestMethod]
    public async Task Table_HasOnlyThisTrainersClients_OrderedByName()
    {
        var otherTrainer = AddUser("Other Trainer", AppRoles.Trainer);
        Client("Zed Client"); Client("Amy Client");
        Client("ZZ Other Trainers Client", trainer: otherTrainer);
        AddUser("Unassigned Client", AppRoles.Client);

        var model = await LoadAsync();

        CollectionAssert.AreEqual(new[] { "Amy Client", "Zed Client" }, model.Clients.Select(c => c.Name).ToArray());
        Assert.AreEqual(2, model.ActiveClients);
    }

    [TestMethod]
    public async Task Table_LatestWeightAndComputedBmi_ComeFromTheNewestMeasurement()
    {
        var client = Client("Alice Client");
        Seed(new HealthMeasurement { ClientId = client, MeasuredOn = Today.AddDays(-10), WeightKg = 90m, HeightCm = 175m },
             new HealthMeasurement { ClientId = client, MeasuredOn = Today.AddDays(-2), WeightKg = 70m, HeightCm = 175m },
             new HealthMeasurement { ClientId = client, MeasuredOn = Today.AddDays(-5), WeightKg = 99m, HeightCm = 175m });

        var row = (await LoadAsync()).Clients.Single();

        Assert.AreEqual(70m, row.WeightKg);
        Assert.AreEqual(22.9m, row.Bmi);
        Assert.AreEqual("Normal", row.BmiCategory);
    }

    [TestMethod]
    public async Task Table_SameDayMeasurements_TheHigherIdWins()
    {
        var client = Client("Alice Client");
        var first = new HealthMeasurement { ClientId = client, MeasuredOn = Today.AddDays(-1), WeightKg = 80m, HeightCm = 175m };
        var second = new HealthMeasurement { ClientId = client, MeasuredOn = Today.AddDays(-1), WeightKg = 78m, HeightCm = 175m };
        Seed(first); Seed(second);

        Assert.AreEqual(78m, (await LoadAsync()).Clients.Single().WeightKg);
    }

    [TestMethod]
    public async Task Table_LastActivity_IsTheLatestAcrossWorkoutMealAndMeasurement()
    {
        var client = Client("Alice Client");
        Seed(new WorkoutLog { ClientId = client, ExerciseName = "Run", LogDate = Today.AddDays(-5), DurationMinutes = 20, CaloriesBurned = 100 },
             new MealLog { ClientId = client, MealType = MealType.Lunch, Description = "Meal", LogDate = Today.AddDays(-2), Calories = 400 },
             new HealthMeasurement { ClientId = client, MeasuredOn = Today.AddDays(-9), WeightKg = 70m, HeightCm = 175m });

        var row = (await LoadAsync()).Clients.Single();

        Assert.AreEqual(Today.AddDays(-2), row.LastActivity);
    }

    [TestMethod]
    public async Task Table_ANewMeasurementIsTheLastActivityToo()
    {
        var client = Client("Alice Client");
        Seed(new WorkoutLog { ClientId = client, ExerciseName = "Run", LogDate = Today.AddDays(-5), DurationMinutes = 20, CaloriesBurned = 100 },
             new HealthMeasurement { ClientId = client, MeasuredOn = Today, WeightKg = 70m, HeightCm = 175m });

        Assert.AreEqual(Today, (await LoadAsync()).Clients.Single().LastActivity);
    }

    [TestMethod]
    public async Task Table_NoMeasurementAndNoLog_GivesNulls()
    {
        Client("Alice Client");

        var row = (await LoadAsync()).Clients.Single();

        Assert.IsNull(row.WeightKg);
        Assert.IsNull(row.Bmi);
        Assert.IsNull(row.BmiCategory);
        Assert.IsNull(row.LastActivity);
        Assert.IsNull(row.PlanTitle);
    }

    [TestMethod]
    public async Task Table_PlanTitle_IsTheNewestActivePlanCoveringToday()
    {
        var client = Client("Alice Client");
        var older = Plan(client, "Older active"); older.StartDate = Today.AddDays(-30);
        var newer = Plan(client, "Newer active"); newer.StartDate = Today.AddDays(-3);
        var archived = Plan(client, "Archived", active: false); archived.StartDate = Today.AddDays(-1);
        var expired = Plan(client, "Expired", endInDays: -1); expired.StartDate = Today.AddDays(-2);
        Seed(older, newer, archived, expired);

        Assert.AreEqual("Newer active", (await LoadAsync()).Clients.Single().PlanTitle);
    }

    // ---- deactivated clients (BR-09) ----

    [TestMethod]
    public async Task DeactivatedClient_StaysInTheTable_ButIsLeftOutOfEveryFigure()
    {
        var active = Client("Active Client");
        var gone = Client("Gone Client", active: false);
        var planGone = Plan(gone, itemDays: [Today]);
        var planActive = Plan(active, itemDays: [Today]);
        Seed(planGone, planActive);
        Seed(LinkedLog(active, planActive, Today));

        var model = await LoadAsync();

        Assert.HasCount(2, model.Clients);
        Assert.IsFalse(model.Clients.Single(c => c.Name == "Gone Client").IsActive);
        Assert.AreEqual(1, model.ActiveClients);
        Assert.AreEqual(1, model.DeactivatedClients);
        Assert.AreEqual(100, model.AverageAdherence);
        Assert.AreEqual(1, model.Breakdown.OnTrack);
        Assert.AreEqual(0, model.Breakdown.AtRisk);
        Assert.IsEmpty(model.NeedsAttention);
    }

    // ---- pending requests (REQ-FUNC-3.6) ----

    // Gherkin: 2 Pending and 1 Approved: the count is 2.
    [TestMethod]
    public async Task Pending_2PendingAnd1Approved_CountsTwo()
    {
        var client = Client("Alice Client");
        Seed(Appt(client, _trainer, 24), Appt(client, _trainer, 48), Appt(client, _trainer, 30, AppointmentStatus.Approved));

        var model = await LoadAsync();

        Assert.AreEqual(2, model.PendingCount);
        Assert.HasCount(2, model.Requests);
    }

    [TestMethod]
    public async Task Pending_ExcludesEndedAndOtherProvidersAndOtherStatuses()
    {
        var client = Client("Alice Client");
        var other = AddUser("Other Trainer", AppRoles.Trainer);
        Seed(Appt(client, _trainer, 24),
             Appt(client, _trainer, -5),                                      // Pending but already ended
             Appt(client, other, 24),                                         // someone else's request
             Appt(client, _trainer, 25, AppointmentStatus.Rejected),
             Appt(client, _trainer, 26, AppointmentStatus.Cancelled),
             Appt(client, _trainer, 27, AppointmentStatus.Completed));

        var model = await LoadAsync();

        Assert.AreEqual(1, model.PendingCount);
    }

    [TestMethod]
    public async Task Pending_TheCountCoversAll_WhileTheListShowsTheNextFiveSoonestFirst()
    {
        var client = Client("Alice Client");
        Seed(Enumerable.Range(1, 7).Reverse().Select(i => (object)Appt(client, _trainer, i * 24, minutes: 45)).ToArray());

        var model = await LoadAsync();

        Assert.AreEqual(7, model.PendingCount);
        Assert.HasCount(5, model.Requests);
        var starts = model.Requests.Select(r => r.StartUtc).ToList();
        CollectionAssert.AreEqual(starts.OrderBy(s => s).ToList(), starts);
        Assert.AreEqual(Now.UtcDateTime.AddHours(24), starts[0]);
        Assert.AreEqual("Alice Client", model.Requests[0].ClientName);
        Assert.AreEqual(45, model.Requests[0].Minutes);
    }

    [TestMethod]
    public async Task Pending_ListsRequestsEvenFromAClientWhoIsNotAssigned()
    {
        var stranger = AddUser("Stranger Client", AppRoles.Client);
        Seed(Appt(stranger, _trainer, 24));

        var model = await LoadAsync();

        Assert.AreEqual(1, model.PendingCount);
        Assert.AreEqual("Stranger Client", model.Requests.Single().ClientName);
        Assert.IsEmpty(model.Clients);   // but the Client is not in the assigned table
    }

    // ---- access ----

    [TestMethod]
    [DataRow(AppRoles.Client)]
    [DataRow(AppRoles.Administrator)]
    [DataRow(null)]
    public async Task GetTrainerAsync_IsNullForEveryoneButATrainer(string? role)
    {
        var caller = role is null ? null : AddUser("Caller", role);
        using var db = Context();

        Assert.IsNull(await ClientDashboardServiceTests.Dashboard(db, caller, role).GetTrainerAsync());
    }

    // ---- query discipline (no timing assertions) ----

    [TestMethod]
    public async Task Summaries_ComeFromOneQuery_AndOnlyTheAdherenceCallsRunPerClient()
    {
        var a = Client("Alice Client"); var b = Client("Bob Client"); Client("Gone Client", active: false);
        Seed(new WorkoutLog { ClientId = a, ExerciseName = "Run", LogDate = Today, DurationMinutes = 20, CaloriesBurned = 100, NotesEnc = "enc-notes" },
             new HealthMeasurement { ClientId = b, MeasuredOn = Today, WeightKg = 70m, HeightCm = 175m, BloodPressureEnc = "enc-bp", HeartRateEnc = "enc-hr" });

        var sql = await CaptureSqlAsync(async db =>
            await new ProgressService(db, new FixedTimeProvider(Now)).GetAssignedClientSummariesAsync(_trainer, Today));

        var rows = sql[0];
        Assert.Contains("[AspNetUsers]", rows);
        Assert.Contains("MAX(", rows);
        Assert.Contains("ORDER BY", rows);
        foreach (var column in new[] { "ExerciseName", "Description", "NotesEnc", "BloodPressureEnc", "HeartRateEnc", "PasswordHash" })
        {
            Assert.DoesNotContain(column, rows, $"The summary query read {column}.");
        }

        // One row query, then four adherence queries for each of the two ACTIVE clients: nothing else per client.
        Assert.HasCount(1 + 4 * 2, sql);
    }

    [TestMethod]
    public async Task PendingQuery_UsesTopAndNeverReadsTheReason()
    {
        var client = Client("Alice Client");
        Seed(Appt(client, _trainer, 24));

        var sql = await CaptureSqlAsync(async db =>
            await new AppointmentService(db, null!, new NotificationService(db), new AuditService(db, TimeProvider.System))
                .GetPendingRequestsAsync(_trainer, Now.UtcDateTime));

        Assert.HasCount(2, sql);   // the COUNT and the page
        Assert.IsTrue(sql.Any(s => s.Contains("COUNT(")));
        Assert.IsTrue(sql.Any(s => s.Contains("TOP(") && s.Contains("ORDER BY")));
        Assert.DoesNotContain("ReasonEnc", string.Join("\n", sql));
    }
}
