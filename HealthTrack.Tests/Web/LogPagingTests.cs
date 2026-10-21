using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-5.8, Gherkin:
//   Given a Client has 25 logs
//   When the Client filters a date range that matches 12
//   Then page 1 shows 10 rows and page 2 shows 2
[TestClass]
[TestCategory("Database")]
public sealed class LogPagingTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    // Makes an HTTP client that acts as a specific user.
    private static HttpClient As(HealthTrackFactory f, string userId)
    {
        var http = f.CreateTestClient(AppRoles.Client);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    // Adds rows straight to the database.
    private static async Task SeedAsync(HealthTrackFactory f, Action<ApplicationDbContext> add)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        add(db);
        await db.SaveChangesAsync();
    }

    // 25 logs, one per day: today, yesterday ... 24 days ago.
    private static Task Seed25WorkoutsAsync(HealthTrackFactory f, string clientId) =>
        SeedAsync(f, db =>
        {
            for (var i = 0; i < 25; i++)
                db.WorkoutLogs.Add(new WorkoutLog
                {
                    ClientId = clientId, LogDate = Today.AddDays(-i),
                    ExerciseName = "Run", DurationMinutes = 30, CaloriesBurned = 100
                });
        });

    // Counts the table rows the page shows.
    private static async Task<int> RowsAsync(HttpClient http, string url)
    {
        var html = await http.GetStringAsync(url);
        return Regex.Matches(html, "class=\"log-row\"").Count;
    }

    // Last 12 days (today and the 11 days before it) = 12 logs.
    private static string Range12 =>
        $"from={Today.AddDays(-11):yyyy-MM-dd}&to={Today:yyyy-MM-dd}";

    // The Gherkin scenario, page 1.
    [TestMethod]
    public async Task GivenRangeMatching12Workouts_WhenOnPage1_ThenTenRowsAreShown()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("pg-w1@test.local", "Str0ng!Pass", AppRoles.Client);
        await Seed25WorkoutsAsync(f, clientId);
        using var http = As(f, clientId);

        Assert.AreEqual(10, await RowsAsync(http, $"/WorkoutLogs?{Range12}&page=1"));
    }

    // The Gherkin scenario, page 2.
    [TestMethod]
    public async Task GivenRangeMatching12Workouts_WhenOnPage2_ThenTwoRowsAreShown()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("pg-w2@test.local", "Str0ng!Pass", AppRoles.Client);
        await Seed25WorkoutsAsync(f, clientId);
        using var http = As(f, clientId);

        Assert.AreEqual(2, await RowsAsync(http, $"/WorkoutLogs?{Range12}&page=2"));
    }

    // No filter: 25 logs make 3 pages, the last one has 5 rows.
    [TestMethod]
    public async Task GivenNoFilter_WhenOnLastPage_ThenRemainingFiveRowsAreShown()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("pg-w3@test.local", "Str0ng!Pass", AppRoles.Client);
        await Seed25WorkoutsAsync(f, clientId);
        using var http = As(f, clientId);

        Assert.AreEqual(5, await RowsAsync(http, "/WorkoutLogs?page=3"));
    }

    // Same rules for meals.
    [TestMethod]
    public async Task GivenRangeMatching12Meals_WhenOnPage2_ThenTwoRowsAreShown()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("pg-m1@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(f, db =>
        {
            for (var i = 0; i < 25; i++)
                db.MealLogs.Add(new MealLog
                {
                    ClientId = clientId, LogDate = Today.AddDays(-i),
                    Description = "Meal", Calories = 300
                });
        });
        using var http = As(f, clientId);

        Assert.AreEqual(10, await RowsAsync(http, $"/MealLogs?{Range12}&page=1"));
        Assert.AreEqual(2, await RowsAsync(http, $"/MealLogs?{Range12}&page=2"));
    }

    // Same rules for measurements.
    [TestMethod]
    public async Task GivenRangeMatching12Measurements_WhenOnPage2_ThenTwoRowsAreShown()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("pg-h1@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(f, db =>
        {
            for (var i = 0; i < 25; i++)
                db.HealthMeasurements.Add(new HealthMeasurement
                {
                    ClientId = clientId, MeasuredOn = Today.AddDays(-i),
                    WeightKg = 70, HeightCm = 170
                });
        });
        using var http = As(f, clientId);

        Assert.AreEqual(10, await RowsAsync(http, $"/Measurements?{Range12}&page=1"));
        Assert.AreEqual(2, await RowsAsync(http, $"/Measurements?{Range12}&page=2"));
    }
}