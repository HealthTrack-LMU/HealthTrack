using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-NF-RELY-5.5: when the database refuses a save, the user sees a friendly message,
// nothing is half-saved and no SQL or exception text leaks. A temporary CHECK constraint or trigger forces the failure.
[TestClass]
[TestCategory("Database")]
public sealed class LogAndArchiveFailureTests
{
    private sealed class World : IDisposable
    {
        public HealthTrackFactory F { get; } = new();
        public string Client { get; private set; } = "";
        public string Trainer { get; private set; } = "";

        public static async Task<World> CreateAsync()
        {
            var w = new World();
            w.Client = await w.F.CreateUserAsync("fl-client@test.local", "Str0ng!Pass", AppRoles.Client);
            w.Trainer = await w.F.CreateUserAsync("fl-trainer@test.local", "Str0ng!Pass", AppRoles.Trainer);
            await w.RunAsync(db => db.Users.Where(u => u.Id == w.Client)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, w.Trainer)));
            return w;
        }

        public HttpClient As(string role, string userId)
        {
            var http = F.CreateTestClient(role);
            http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
            return http;
        }

        public async Task<T> RunAsync<T>(Func<ApplicationDbContext, Task<T>> query)
        {
            using var scope = F.Services.CreateScope();
            return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
        }

        // Raw SQL that makes one kind of write fail (NOCHECK keeps existing rows valid).
        public Task SqlAsync(string sql) =>
            RunAsync(db => db.Database.ExecuteSqlRawAsync(sql));

        public void Dispose() => F.Dispose();
    }

    // The page must show the friendly text and nothing technical.
    private static async Task AssertFriendlyAsync(HttpResponseMessage response)
    {
        var html = await response.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "could not be saved");
        foreach (var leak in new[] { "Exception", "CK_Test", "SqlClient", "constraint", "INSERT INTO", "UPDATE [" })
            Assert.DoesNotContain(leak, html);
    }

    private static string Today => DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");

    [TestMethod]
    public async Task GivenTheDatabaseRefusesTheSave_WhenCreatingLogs_ThenFriendlyFormErrorAndNothingIsSaved()
    {
        using var w = await World.CreateAsync();
        await w.SqlAsync("ALTER TABLE [WorkoutLogs] WITH NOCHECK ADD CONSTRAINT [CK_Test_W] CHECK ([Id] < 0)");
        await w.SqlAsync("ALTER TABLE [MealLogs] WITH NOCHECK ADD CONSTRAINT [CK_Test_M] CHECK ([Id] < 0)");
        await w.SqlAsync("ALTER TABLE [HealthMeasurements] WITH NOCHECK ADD CONSTRAINT [CK_Test_H] CHECK ([Id] < 0)");
        using var http = w.As(AppRoles.Client, w.Client);

        var workout = await FormHelper.PostFormAsync(http, "/WorkoutLogs/Create", "/WorkoutLogs/Create",
            [new("LogDate", Today), new("ExerciseName", "Run"), new("DurationMinutes", "30"), new("CaloriesBurned", "200"), new("Notes", "secret note")]);
        var meal = await FormHelper.PostFormAsync(http, "/MealLogs/Create", "/MealLogs/Create",
            [new("LogDate", Today), new("MealType", "Breakfast"), new("Description", "Oats"), new("Calories", "300")]);
        var measurement = await FormHelper.PostFormAsync(http, "/Measurements/Create", "/Measurements/Create",
            [new("MeasuredOn", Today), new("WeightKg", "70"), new("HeightCm", "170")]);

        foreach (var response in new[] { workout, meal, measurement })
        {
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            await AssertFriendlyAsync(response);
        }

        // The form is shown again with what the user typed.
        StringAssert.Contains(await workout.Content.ReadAsStringAsync(), "secret note");
        Assert.AreEqual(0, await w.RunAsync(db => db.WorkoutLogs.CountAsync(l => l.ClientId == w.Client)));
        Assert.AreEqual(0, await w.RunAsync(db => db.MealLogs.CountAsync(l => l.ClientId == w.Client)));
        Assert.AreEqual(0, await w.RunAsync(db => db.HealthMeasurements.CountAsync(m => m.ClientId == w.Client)));
    }

    [TestMethod]
    public async Task GivenTheDatabaseRefusesTheDelete_WhenDeletingALog_ThenRedirectWithFriendlyErrorAndTheLogStays()
    {
        using var w = await World.CreateAsync();
        var id = await w.RunAsync(async db =>
        {
            var log = new WorkoutLog { ClientId = w.Client, LogDate = DateOnly.FromDateTime(DateTime.Today), ExerciseName = "Run", DurationMinutes = 30, CaloriesBurned = 100 };
            db.WorkoutLogs.Add(log);
            await db.SaveChangesAsync();
            return log.Id;
        });
        await w.SqlAsync("CREATE TRIGGER [TR_Test_NoDelete] ON [WorkoutLogs] INSTEAD OF DELETE AS THROW 50000, 'blocked by test', 1");
        using var http = w.As(AppRoles.Client, w.Client);

        var response = await FormHelper.PostFormAsync(http, "/WorkoutLogs", $"/WorkoutLogs/Delete/{id}", []);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/WorkoutLogs", response.Headers.Location!.OriginalString);
        var list = await http.GetAsync("/WorkoutLogs");
        var html = await list.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "could not be deleted");
        Assert.DoesNotContain("blocked by test", html);
        Assert.AreEqual(1, await w.RunAsync(db => db.WorkoutLogs.CountAsync(l => l.Id == id)));
    }

    [TestMethod]
    public async Task GivenTheDatabaseRefusesTheArchive_WhenArchivingPlans_ThenRedirectWithFriendlyErrorAndPlansStayActive()
    {
        using var w = await World.CreateAsync();
        var (workoutId, dietId) = await w.RunAsync(async db =>
        {
            var start = DateOnly.FromDateTime(DateTime.Today);
            var workout = new WorkoutPlan { TrainerId = w.Trainer, ClientId = w.Client, Title = "Legs", StartDate = start, EndDate = start.AddDays(28) };
            var diet = new DietPlan { TrainerId = w.Trainer, ClientId = w.Client, Title = "Cut", DailyCalorieTarget = 2000, StartDate = start, EndDate = start.AddDays(28) };
            db.WorkoutPlans.Add(workout);
            db.DietPlans.Add(diet);
            await db.SaveChangesAsync();
            return (workout.Id, diet.Id);
        });
        await w.SqlAsync("ALTER TABLE [WorkoutPlans] WITH NOCHECK ADD CONSTRAINT [CK_Test_WP] CHECK ([IsActive] = 1)");
        await w.SqlAsync("ALTER TABLE [DietPlans] WITH NOCHECK ADD CONSTRAINT [CK_Test_DP] CHECK ([IsActive] = 1)");
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        foreach (var (controller, id) in new[] { ("WorkoutPlans", workoutId), ("DietPlans", dietId) })
        {
            var response = await FormHelper.PostFormAsync(http, $"/{controller}", $"/{controller}/Archive/{id}", []);

            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
            Assert.AreEqual($"/{controller}", response.Headers.Location!.OriginalString);
            var html = await (await http.GetAsync($"/{controller}")).Content.ReadAsStringAsync();
            StringAssert.Contains(html, "could not be archived");
            Assert.DoesNotContain("CK_Test", html);
        }

        Assert.IsTrue(await w.RunAsync(db => db.WorkoutPlans.Where(p => p.Id == workoutId).Select(p => p.IsActive).SingleAsync()));
        Assert.IsTrue(await w.RunAsync(db => db.DietPlans.Where(p => p.Id == dietId).Select(p => p.IsActive).SingleAsync()));
        Assert.AreEqual(0, await w.RunAsync(db => db.AuditLogs.CountAsync(a => a.Action.EndsWith("PlanArchived"))));
    }
}
