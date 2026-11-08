using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-5.9: a Client can link a workout or meal log to an item of the active plan,
// so ProgressService.GetAdherence can count it. The dropdown shows today's active plan items only.
[TestClass]
[TestCategory("Database")]
public sealed class LogPlanLinkTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    // Makes an HTTP client that acts as a specific user.
    private static HttpClient As(HealthTrackFactory f, string userId)
    {
        var http = f.CreateTestClient(AppRoles.Client);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    // Active workout plan for the client: one item today ("Squats") and one on another day ("Rowing").
    private static async Task<(int TodayItemId, int OtherDayItemId)> SeedWorkoutPlanAsync(
        HealthTrackFactory f, string trainerId, string clientId)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var plan = new WorkoutPlan
        {
            TrainerId = trainerId, ClientId = clientId, Title = "Strength", IsActive = true,
            StartDate = Today.AddDays(-3), EndDate = Today.AddDays(30),
            Items =
            {
                new WorkoutPlanItem { DayOfWeek = Today.DayOfWeek, ExerciseName = "Squats" },
                new WorkoutPlanItem { DayOfWeek = (DayOfWeek)(((int)Today.DayOfWeek + 1) % 7), ExerciseName = "Rowing" }
            }
        };
        db.WorkoutPlans.Add(plan);
        await db.SaveChangesAsync();
        return (plan.Items.First(i => i.ExerciseName == "Squats").Id,
                plan.Items.First(i => i.ExerciseName == "Rowing").Id);
    }

    // Active diet plan for the client with one item ("Oats").
    private static async Task<int> SeedDietPlanAsync(HealthTrackFactory f, string trainerId, string clientId)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var plan = new DietPlan
        {
            TrainerId = trainerId, ClientId = clientId, Title = "Lean", IsActive = true,
            DailyCalorieTarget = 2000, StartDate = Today.AddDays(-3), EndDate = Today.AddDays(30),
            Items = { new DietPlanItem { MealType = MealType.Breakfast, Description = "Oats", Calories = 400 } }
        };
        db.DietPlans.Add(plan);
        await db.SaveChangesAsync();
        return plan.Items.Single().Id;
    }

    private static List<KeyValuePair<string, string>> WorkoutForm(string planItemId) =>
    [
        new("LogDate", Today.ToString("yyyy-MM-dd")), new("ExerciseName", "Squats"),
        new("DurationMinutes", "30"), new("CaloriesBurned", "200"), new("WorkoutPlanItemId", planItemId)
    ];

    private static List<KeyValuePair<string, string>> MealForm(string planItemId) =>
    [
        new("LogDate", Today.ToString("yyyy-MM-dd")), new("MealType", "0"),
        new("Description", "Oats"), new("Calories", "400"), new("DietPlanItemId", planItemId)
    ];

    // The dropdown offers today's item and hides items planned for other days.
    [TestMethod]
    public async Task GivenPlanItems_WhenClientOpensWorkoutLogs_ThenOnlyTodaysItemIsOffered()
    {
        using var f = new HealthTrackFactory();
        var trainerId = await f.CreateUserAsync("lp-t1@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var clientId = await f.CreateUserAsync("lp-c1@test.local", "Str0ng!Pass", AppRoles.Client);
        var (todayId, otherId) = await SeedWorkoutPlanAsync(f, trainerId, clientId);
        using var http = As(f, clientId);

        var html = await http.GetStringAsync("/WorkoutLogs");

        StringAssert.Contains(html, $"<option value=\"{todayId}\"");
        Assert.DoesNotContain($"<option value=\"{otherId}\"", html);
    }

    // The selected item id is saved on the log.
    [TestMethod]
    public async Task GivenTodaysPlanItem_WhenClientLogsWorkoutLinkedToIt_ThenTheItemIdIsSaved()
    {
        using var f = new HealthTrackFactory();
        var trainerId = await f.CreateUserAsync("lp-t2@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var clientId = await f.CreateUserAsync("lp-c2@test.local", "Str0ng!Pass", AppRoles.Client);
        var (todayId, _) = await SeedWorkoutPlanAsync(f, trainerId, clientId);
        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/WorkoutLogs/Create", "/WorkoutLogs/Create", WorkoutForm(todayId.ToString()));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var log = await db.WorkoutLogs.AsNoTracking().SingleAsync(l => l.ClientId == clientId);
        Assert.AreEqual(todayId, log.WorkoutPlanItemId);
    }

    // The link is optional: leaving it blank still saves the log.
    [TestMethod]
    public async Task GivenNoPlanItemChosen_WhenClientLogsWorkout_ThenItIsSavedWithoutALink()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("lp-c3@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/WorkoutLogs/Create", "/WorkoutLogs/Create", WorkoutForm(""));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.IsNull((await db.WorkoutLogs.AsNoTracking().SingleAsync(l => l.ClientId == clientId)).WorkoutPlanItemId);
    }

    // A client cannot link a log to an item of someone else's plan.
    [TestMethod]
    public async Task GivenAnotherClientsPlanItem_WhenClientLogsWorkoutLinkedToIt_ThenItIsRejectedAndNothingIsSaved()
    {
        using var f = new HealthTrackFactory();
        var trainerId = await f.CreateUserAsync("lp-t4@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var owner = await f.CreateUserAsync("lp-owner@test.local", "Str0ng!Pass", AppRoles.Client);
        var other = await f.CreateUserAsync("lp-other@test.local", "Str0ng!Pass", AppRoles.Client);
        var (ownersItemId, _) = await SeedWorkoutPlanAsync(f, trainerId, owner);
        using var http = As(f, other);

        var response = await FormHelper.PostFormAsync(http, "/WorkoutLogs/Create", "/WorkoutLogs/Create", WorkoutForm(ownersItemId.ToString()));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "WorkoutPlanItemId"));
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(0, await db.WorkoutLogs.CountAsync(l => l.ClientId == other));
    }

    // Same rules for meals: the dropdown offers the active diet plan item and its id is saved.
    [TestMethod]
    public async Task GivenActiveDietPlanItem_WhenClientLogsMealLinkedToIt_ThenItIsOfferedAndTheItemIdIsSaved()
    {
        using var f = new HealthTrackFactory();
        var trainerId = await f.CreateUserAsync("lp-t5@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var clientId = await f.CreateUserAsync("lp-c5@test.local", "Str0ng!Pass", AppRoles.Client);
        var itemId = await SeedDietPlanAsync(f, trainerId, clientId);
        using var http = As(f, clientId);

        var html = await http.GetStringAsync("/MealLogs");
        var response = await FormHelper.PostFormAsync(http, "/MealLogs/Create", "/MealLogs/Create", MealForm(itemId.ToString()));

        StringAssert.Contains(html, $"<option value=\"{itemId}\"");
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(itemId, (await db.MealLogs.AsNoTracking().SingleAsync(l => l.ClientId == clientId)).DietPlanItemId);
    }

    // A client cannot link a meal to an item of someone else's diet plan.
    [TestMethod]
    public async Task GivenAnotherClientsDietPlanItem_WhenClientLogsMealLinkedToIt_ThenItIsRejectedAndNothingIsSaved()
    {
        using var f = new HealthTrackFactory();
        var trainerId = await f.CreateUserAsync("lp-t6@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var owner = await f.CreateUserAsync("lp-owner2@test.local", "Str0ng!Pass", AppRoles.Client);
        var other = await f.CreateUserAsync("lp-other2@test.local", "Str0ng!Pass", AppRoles.Client);
        var ownersItemId = await SeedDietPlanAsync(f, trainerId, owner);
        using var http = As(f, other);

        var response = await FormHelper.PostFormAsync(http, "/MealLogs/Create", "/MealLogs/Create", MealForm(ownersItemId.ToString()));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "DietPlanItemId"));
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(0, await db.MealLogs.CountAsync(l => l.ClientId == other));
    }
}
