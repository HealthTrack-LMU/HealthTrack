using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// BR-08 and REQ-NF-SEC-3.5 on the plan pages: the Administrator has no access, and a Client cannot use the
// Trainer-only actions. REQ-NF-USAB-4.3: every Delete and Archive form carries a confirmation text that names the record.
// (The pop-up itself is JavaScript; these tests only check the text that the page puts in data-confirm.)
[TestClass]
[TestCategory("Database")]
public sealed class PlanRolesAndConfirmationTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    private sealed class World : IDisposable
    {
        public HealthTrackFactory F { get; } = new();
        public string Client { get; private set; } = "";
        public string Trainer { get; private set; } = "";
        public int WorkoutPlan { get; private set; }
        public int DietPlan { get; private set; }

        public static async Task<World> CreateAsync(string workoutTitle = "Legs", string dietTitle = "Cut")
        {
            var w = new World();
            w.Client = await w.F.CreateUserAsync("rc-client@test.local", "Str0ng!Pass", AppRoles.Client);
            w.Trainer = await w.F.CreateUserAsync("rc-trainer@test.local", "Str0ng!Pass", AppRoles.Trainer);
            await w.RunAsync(async db =>
            {
                await db.Users.Where(u => u.Id == w.Client).ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, w.Trainer));
                var workout = new WorkoutPlan
                {
                    TrainerId = w.Trainer, ClientId = w.Client, Title = workoutTitle, StartDate = Today, EndDate = Today.AddDays(7),
                    Items = { new WorkoutPlanItem { DayOfWeek = Today.DayOfWeek, ExerciseName = "Squats", Reps = 10 } }
                };
                var diet = new DietPlan
                {
                    TrainerId = w.Trainer, ClientId = w.Client, Title = dietTitle, DailyCalorieTarget = 2000, StartDate = Today, EndDate = Today.AddDays(7),
                    Items = { new DietPlanItem { MealType = MealType.Breakfast, Description = "Oats", Calories = 300 } }
                };
                db.WorkoutPlans.Add(workout);
                db.DietPlans.Add(diet);
                await db.SaveChangesAsync();
                w.WorkoutPlan = workout.Id;
                w.DietPlan = diet.Id;
                return 0;
            });
            return w;
        }

        public HttpClient As(string role, string? userId = null)
        {
            var http = F.CreateTestClient(role);
            if (userId is not null) http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
            return http;
        }

        public async Task<T> RunAsync<T>(Func<ApplicationDbContext, Task<T>> query)
        {
            using var scope = F.Services.CreateScope();
            return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
        }

        public void Dispose() => F.Dispose();
    }

    private static void AssertDenied(HttpResponseMessage r, string what)
    {
        Assert.AreEqual(HttpStatusCode.Redirect, r.StatusCode, what);
        StringAssert.EndsWith(r.Headers.Location!.OriginalString.Split('?')[0], "/Error/AccessDenied", what);
    }

    // ================= A. Role access on the plan pages =================

    [TestMethod]
    public async Task GivenAnAdministrator_WhenTheyOpenAPlanPage_ThenAccessIsDenied()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Administrator);

        foreach (var url in new[]
                 {
                     "/WorkoutPlans", "/DietPlans",
                     $"/WorkoutPlans/Details/{w.WorkoutPlan}", $"/DietPlans/Details/{w.DietPlan}",
                     "/WorkoutPlans/Create", "/DietPlans/Create"
                 })
        {
            AssertDenied(await http.GetAsync(url), $"Administrator on {url}");
        }
    }

    [TestMethod]
    public async Task GivenAClient_WhenTheyUseTrainerOnlyPlanActions_ThenAccessIsDeniedAndNothingChanges()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Client, w.Client);
        var form = new List<KeyValuePair<string, string>>
        {
            new("ClientId", w.Client), new("Title", "Hijacked"), new("DailyCalorieTarget", "2000"),
            new("StartDate", Today.ToString("yyyy-MM-dd")), new("EndDate", Today.AddDays(7).ToString("yyyy-MM-dd")),
            new("Items[0].DayOfWeek", "Monday"), new("Items[0].ExerciseName", "Hack"), new("Items[0].Reps", "5"),
            new("Items[0].MealType", "Breakfast"), new("Items[0].Description", "Hack"), new("Items[0].Calories", "100")
        };

        foreach (var url in new[] { "/WorkoutPlans/Create", "/DietPlans/Create", $"/WorkoutPlans/Edit/{w.WorkoutPlan}", $"/DietPlans/Edit/{w.DietPlan}" })
        {
            AssertDenied(await http.GetAsync(url), $"Client GET {url}");
        }

        foreach (var url in new[]
                 {
                     "/WorkoutPlans/Create", "/DietPlans/Create",
                     $"/WorkoutPlans/Edit/{w.WorkoutPlan}", $"/DietPlans/Edit/{w.DietPlan}",
                     $"/WorkoutPlans/Archive/{w.WorkoutPlan}", $"/DietPlans/Archive/{w.DietPlan}"
                 })
        {
            // /Manage is a page every signed-in user can open, so it supplies a valid anti-forgery token.
            AssertDenied(await FormHelper.PostFormAsync(http, "/Manage", url, form), $"Client POST {url}");
        }

        Assert.AreEqual(1, await w.RunAsync(db => db.WorkoutPlans.CountAsync(p => p.TrainerId == w.Trainer)));
        Assert.AreEqual(1, await w.RunAsync(db => db.DietPlans.CountAsync(p => p.TrainerId == w.Trainer)));
        var workout = await w.RunAsync(db => db.WorkoutPlans.AsNoTracking().SingleAsync(p => p.Id == w.WorkoutPlan));
        var diet = await w.RunAsync(db => db.DietPlans.AsNoTracking().SingleAsync(p => p.Id == w.DietPlan));
        Assert.AreEqual("Legs", workout.Title);
        Assert.IsTrue(workout.IsActive);
        Assert.AreEqual("Cut", diet.Title);
        Assert.IsTrue(diet.IsActive);
        Assert.AreEqual(0, await w.RunAsync(db => db.AuditLogs.CountAsync(a => a.Action.EndsWith("PlanArchived") || a.Action.EndsWith("PlanEdited") || a.Action.EndsWith("PlanCreated"))));
    }

    // ================= B. Confirmation texts name the record =================

    // The page is HTML-encoded (quotes become entities), so decode it before looking for the text.
    private static async Task<string> DecodedAsync(HttpClient http, string url) =>
        WebUtility.HtmlDecode(await http.GetStringAsync(url));

    [TestMethod]
    public async Task GivenOneLogOfEachKind_WhenTheListsAreOpened_ThenTheDeleteConfirmationNamesTheRecord()
    {
        using var w = await World.CreateAsync();
        var date = new DateOnly(2026, 3, 5);
        await w.RunAsync(async db =>
        {
            db.WorkoutLogs.Add(new WorkoutLog { ClientId = w.Client, LogDate = date, ExerciseName = "Zumba Blast", DurationMinutes = 30, CaloriesBurned = 100 });
            db.MealLogs.Add(new MealLog { ClientId = w.Client, LogDate = date, MealType = MealType.Dinner, Description = "Soup", Calories = 300 });
            db.HealthMeasurements.Add(new HealthMeasurement { ClientId = w.Client, MeasuredOn = date, WeightKg = 70, HeightCm = 170 });
            return await db.SaveChangesAsync();
        });
        using var http = w.As(AppRoles.Client, w.Client);
        var shown = date.ToString("dd MMM yyyy");

        StringAssert.Contains(await DecodedAsync(http, "/WorkoutLogs"), $"data-confirm=\"Delete the workout 'Zumba Blast' on {shown}?\"");
        StringAssert.Contains(await DecodedAsync(http, "/MealLogs"), $"data-confirm=\"Delete the Dinner meal on {shown}?\"");
        StringAssert.Contains(await DecodedAsync(http, "/Measurements"), $"data-confirm=\"Delete the measurement of {shown}?\"");
    }

    [TestMethod]
    public async Task GivenActivePlans_WhenTheTrainerOpensTheLists_ThenTheArchiveConfirmationNamesThePlan()
    {
        using var w = await World.CreateAsync("Zebra Strength 77", "Kiwi Cut 88");
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        StringAssert.Contains(await DecodedAsync(http, "/WorkoutPlans"), "data-confirm=\"Archive the plan 'Zebra Strength 77'?");
        StringAssert.Contains(await DecodedAsync(http, "/DietPlans"), "data-confirm=\"Archive the plan 'Kiwi Cut 88'?");
    }
}
