using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-8.2, REQ-NF-RELY-5.4. Gherkin:
//   Given a Trainer saves a new workout plan for a Client
//   When the plan is saved
//   Then the Client gets a new plan notification
// The plan, its alert and the audit row are saved in one transaction: if the alert fails, nothing is kept.
[TestClass]
[TestCategory("Database")]
public sealed class PlanAlertAtomicityTests
{
    private sealed class World : IDisposable
    {
        public HealthTrackFactory F { get; } = new();
        public string Client { get; private set; } = "";
        public string Trainer { get; private set; } = "";
        public string Stranger { get; private set; } = "";

        public static async Task<World> CreateAsync()
        {
            var w = new World();
            w.Client = await w.F.CreateUserAsync("pa-client@test.local", "Str0ng!Pass", AppRoles.Client);
            w.Trainer = await w.F.CreateUserAsync("pa-trainer@test.local", "Str0ng!Pass", AppRoles.Trainer);
            w.Stranger = await w.F.CreateUserAsync("pa-stranger@test.local", "Str0ng!Pass", AppRoles.Client);
            using var scope = w.F.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users
                .Where(u => u.Id == w.Client).ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, w.Trainer));
            return w;
        }

        public HttpClient As(string role, string userId)
        {
            var http = F.CreateTestClient(role);
            http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
            return http;
        }

        public async Task<T> QueryAsync<T>(Func<ApplicationDbContext, Task<T>> query)
        {
            using var scope = F.Services.CreateScope();
            return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
        }

        // Makes saving any NEW notification fail (Id is never negative); existing rows are not re-checked.
        public async Task BlockNotificationsAsync()
        {
            using var scope = F.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database
                .ExecuteSqlRawAsync("ALTER TABLE [Notifications] WITH NOCHECK ADD CONSTRAINT [CK_Test_NoNotes] CHECK ([Id] < 0)");
        }

        public void Dispose() => F.Dispose();
    }

    private static List<KeyValuePair<string, string>> WorkoutForm(string clientId, string title) =>
    [
        new("ClientId", clientId), new("Title", title), new("StartDate", "2026-11-01"), new("EndDate", "2026-11-28"),
        new("Items[0].DayOfWeek", "Monday"), new("Items[0].ExerciseName", "Squats"), new("Items[0].Reps", "10")
    ];

    private static List<KeyValuePair<string, string>> DietForm(string clientId, string title) =>
    [
        new("ClientId", clientId), new("Title", title), new("DailyCalorieTarget", "2000"),
        new("StartDate", "2026-11-01"), new("EndDate", "2026-11-28"),
        new("Items[0].MealType", "Breakfast"), new("Items[0].Description", "Oats"), new("Items[0].Calories", "300")
    ];

    // 11. One alert per create and per edit, with the plan as the related item.
    [TestMethod]
    public async Task GivenAssignedTrainer_WhenCreatingAndEditingPlans_ThenTheClientGetsExactlyOneAlertEach()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        await FormHelper.PostFormAsync(http, "/WorkoutPlans/Create", "/WorkoutPlans/Create", WorkoutForm(w.Client, "Legs"));
        await FormHelper.PostFormAsync(http, "/DietPlans/Create", "/DietPlans/Create", DietForm(w.Client, "Cut"));

        var workoutId = await w.QueryAsync(db => db.WorkoutPlans.Where(p => p.TrainerId == w.Trainer).Select(p => p.Id).SingleAsync());
        var dietId = await w.QueryAsync(db => db.DietPlans.Where(p => p.TrainerId == w.Trainer).Select(p => p.Id).SingleAsync());
        var alerts = await w.QueryAsync(db => db.Notifications.AsNoTracking().Where(n => n.UserId == w.Client).ToListAsync());
        Assert.HasCount(2, alerts);
        Assert.IsTrue(alerts.All(a => a.Type == NotificationType.Alert));
        Assert.IsTrue(alerts.Any(a => a.RelatedType == "WorkoutPlan" && a.RelatedId == workoutId));
        Assert.IsTrue(alerts.Any(a => a.RelatedType == "DietPlan" && a.RelatedId == dietId));

        await FormHelper.PostFormAsync(http, "/WorkoutPlans/Create", $"/WorkoutPlans/Edit/{workoutId}", WorkoutForm(w.Client, "Legs v2"));
        await FormHelper.PostFormAsync(http, "/DietPlans/Create", $"/DietPlans/Edit/{dietId}", DietForm(w.Client, "Cut v2"));

        var after = await w.QueryAsync(db => db.Notifications.AsNoTracking().Where(n => n.UserId == w.Client).ToListAsync());
        Assert.HasCount(4, after);
        Assert.AreEqual(1, after.Count(a => a.RelatedType == "WorkoutPlan" && a.Message.Contains("updated")));
        Assert.AreEqual(1, after.Count(a => a.RelatedType == "DietPlan" && a.Message.Contains("updated")));
    }

    // 12. A failing alert leaves no plan, no items and no audit row.
    [TestMethod]
    public async Task GivenNotificationsAreBlocked_WhenCreatingAPlan_ThenFriendlyErrorAndNothingIsKept()
    {
        using var w = await World.CreateAsync();
        await w.BlockNotificationsAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var workout = await FormHelper.PostFormAsync(http, "/WorkoutPlans/Create", "/WorkoutPlans/Create", WorkoutForm(w.Client, "Legs"));
        var diet = await FormHelper.PostFormAsync(http, "/DietPlans/Create", "/DietPlans/Create", DietForm(w.Client, "Cut"));

        foreach (var response in new[] { workout, diet })
        {
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            StringAssert.Contains(html, "could not be saved");
            Assert.DoesNotContain("Exception", html);
        }

        Assert.AreEqual(0, await w.QueryAsync(db => db.WorkoutPlans.CountAsync(p => p.TrainerId == w.Trainer)));
        Assert.AreEqual(0, await w.QueryAsync(db => db.WorkoutPlanItems.CountAsync(i => i.WorkoutPlan.TrainerId == w.Trainer)));
        Assert.AreEqual(0, await w.QueryAsync(db => db.DietPlans.CountAsync(p => p.TrainerId == w.Trainer)));
        Assert.AreEqual(0, await w.QueryAsync(db => db.DietPlanItems.CountAsync(i => i.DietPlan.TrainerId == w.Trainer)));
        Assert.AreEqual(0, await w.QueryAsync(db => db.AuditLogs.CountAsync(a => a.UserId == w.Trainer && (a.Action.StartsWith("WorkoutPlan") || a.Action.StartsWith("DietPlan")))));
    }

    [TestMethod]
    public async Task GivenNotificationsAreBlocked_WhenEditingAPlan_ThenThePlanKeepsItsOldValues()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);
        await FormHelper.PostFormAsync(http, "/WorkoutPlans/Create", "/WorkoutPlans/Create", WorkoutForm(w.Client, "Legs"));
        await FormHelper.PostFormAsync(http, "/DietPlans/Create", "/DietPlans/Create", DietForm(w.Client, "Cut"));
        var workoutId = await w.QueryAsync(db => db.WorkoutPlans.Where(p => p.TrainerId == w.Trainer).Select(p => p.Id).SingleAsync());
        var dietId = await w.QueryAsync(db => db.DietPlans.Where(p => p.TrainerId == w.Trainer).Select(p => p.Id).SingleAsync());
        await w.BlockNotificationsAsync();

        var workout = await FormHelper.PostFormAsync(http, "/WorkoutPlans/Create", $"/WorkoutPlans/Edit/{workoutId}", WorkoutForm(w.Client, "Changed"));
        var diet = await FormHelper.PostFormAsync(http, "/DietPlans/Create", $"/DietPlans/Edit/{dietId}", DietForm(w.Client, "Changed"));

        Assert.AreEqual(HttpStatusCode.OK, workout.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, diet.StatusCode);
        Assert.AreEqual("Legs", await w.QueryAsync(db => db.WorkoutPlans.Where(p => p.Id == workoutId).Select(p => p.Title).SingleAsync()));
        Assert.AreEqual("Cut", await w.QueryAsync(db => db.DietPlans.Where(p => p.Id == dietId).Select(p => p.Title).SingleAsync()));
        Assert.AreEqual("Squats", await w.QueryAsync(db => db.WorkoutPlanItems.Where(i => i.WorkoutPlan.TrainerId == w.Trainer).Select(i => i.ExerciseName).SingleAsync()));
        Assert.AreEqual(0, await w.QueryAsync(db => db.AuditLogs.CountAsync(a => a.UserId == w.Trainer && (a.Action == "WorkoutPlanEdited" || a.Action == "DietPlanEdited"))));
    }

    // 13. BR-03 still holds: no plan and no alert for an unassigned client.
    [TestMethod]
    public async Task GivenUnassignedClient_WhenTrainerCreatesAPlan_ThenNoPlanAndNoAlert()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        await FormHelper.PostFormAsync(http, "/WorkoutPlans/Create", "/WorkoutPlans/Create", WorkoutForm(w.Stranger, "Legs"));
        await FormHelper.PostFormAsync(http, "/DietPlans/Create", "/DietPlans/Create", DietForm(w.Stranger, "Cut"));

        Assert.AreEqual(0, await w.QueryAsync(db => db.WorkoutPlans.CountAsync(p => p.TrainerId == w.Trainer)));
        Assert.AreEqual(0, await w.QueryAsync(db => db.DietPlans.CountAsync(p => p.TrainerId == w.Trainer)));
        Assert.AreEqual(0, await w.QueryAsync(db => db.Notifications.CountAsync(n => n.UserId == w.Stranger)));
    }

    // 14. Gap in AppointmentNotificationTests: the request alert (exactly one, with the appointment as related item).
    [TestMethod]
    public async Task GivenClientRequestsAnAppointment_WhenSaved_ThenTheProviderGetsExactlyOneAlertWithTheAppointmentAsRelated()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Client, w.Client);
        var date = DateTime.Now.AddDays(3).ToString("yyyy-MM-dd");

        var response = await FormHelper.PostFormAsync(http, "/Appointments/Create", "/Appointments/Create",
        [
            new("ProviderId", w.Trainer), new("Date", date), new("Time", "10:00"), new("DurationMinutes", "45"), new("Reason", "Check-in")
        ]);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var appointmentId = await w.QueryAsync(db => db.Appointments.Where(a => a.ClientId == w.Client).Select(a => a.Id).SingleAsync());
        var alert = (await w.QueryAsync(db => db.Notifications.AsNoTracking().Where(n => n.UserId == w.Trainer).ToListAsync())).Single();
        Assert.AreEqual(NotificationType.Alert, alert.Type);
        Assert.AreEqual("Appointment", alert.RelatedType);
        Assert.AreEqual(appointmentId, alert.RelatedId);
        Assert.AreEqual(0, await w.QueryAsync(db => db.Notifications.CountAsync(n => n.UserId == w.Client)));
    }

    // 15. The old helper is gone and nothing refers to it.
    [TestMethod]
    public void AlertQueue_NoLongerExists()
    {
        var root = FindRoot();
        Assert.IsFalse(File.Exists(Path.Combine(root, "Services", "AlertQueue.cs")));
        var users = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.EndsWith("PlanAlertAtomicityTests.cs", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("AlertQueue", StringComparison.Ordinal)).ToList();
        Assert.IsEmpty(users, string.Join(", ", users));
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "HealthTrack.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("HealthTrack.csproj not found.");
    }
}
