using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Tests.Services;
using Microsoft.Extensions.DependencyInjection;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Web;

/// <summary>
/// Client /Progress page and its three JSON endpoints (REQ-FUNC-7.1 to 7.4, BR-02, BR-06, BR-08).
/// Today is fixed to Wednesday 2026-11-04 through the factory clock.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed partial class ProgressPageTests
{
    private const string Password = "Client@12345";
    private static readonly DateOnly Today = new(2026, 11, 4);

    private static HealthTrackFactory NewFactory() => new()
    {
        Clock = new FixedTimeProvider(new DateTimeOffset(Today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero))
    };

    private static async Task<string> NewClientAsync(HealthTrackFactory factory, string name) =>
        await factory.CreateUserAsync($"{name}@test.local", Password, AppRoles.Client);

    private static HttpClient SignedIn(HealthTrackFactory factory, string userId)
    {
        var http = factory.CreateTestClient(AppRoles.Client);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    private static void Seed(HealthTrackFactory factory, params object[] entities)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        context.AddRange(entities);
        context.SaveChanges();
    }

    private static HealthMeasurement Measurement(string clientId, int daysAgo, decimal weight = 70m, decimal height = 175m)
    {
        var m = ValidMeasurement();
        m.ClientId = clientId;
        m.MeasuredOn = Today.AddDays(-daysAgo);
        m.WeightKg = weight;
        m.HeightCm = height;
        return m;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    // ---------- C1 to C3: server-rendered BMI card ----------

    [TestMethod]
    public async Task GivenMeasurement70kgAt175cm_WhenClientOpensProgress_ThenBmi22Point9AndNormalAreRendered()
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c1");
        Seed(factory, Measurement(id, 2, 70m, 175m));
        using var http = SignedIn(factory, id);

        var response = await http.GetAsync("/Progress");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("22.9", html);
        Assert.Contains("Normal", html);
        Assert.Contains("70.0 kg at 175 cm", html);
    }

    [TestMethod]
    public async Task GivenNoMeasurements_WhenClientOpensProgress_ThenEmptyStateIsShown()
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c2");
        using var http = SignedIn(factory, id);

        var response = await http.GetAsync("/Progress");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("No measurements yet", html);
    }

    [TestMethod]
    public async Task GivenOnlyA60DayOldMeasurement_WhenClientOpensProgress_ThenBmiIsStillShown()
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c3");
        Seed(factory, Measurement(id, 60, 80m, 175m));
        using var http = SignedIn(factory, id);

        var html = await (await http.GetAsync("/Progress")).Content.ReadAsStringAsync();

        Assert.Contains("26.1", html);
        Assert.Contains("Overweight", html);
        Assert.DoesNotContain("No measurements yet", html);
    }

    // ---------- C4, C5: weight endpoint ----------

    [TestMethod]
    public async Task GivenDataOver120Days_WhenWeightDataFor90Days_ThenOnlyLast90DaysOldestFirstWithCategories()
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c4a");
        var other = await NewClientAsync(factory, "c4b");
        Seed(factory,
            Measurement(id, 120, 90m), Measurement(id, 100, 85m), Measurement(id, 91, 84m), Measurement(id, 90, 80m),
            Measurement(id, 30, 75m), Measurement(id, 1, 70m), Measurement(other, 5, 150m));
        using var http = SignedIn(factory, id);

        // The other client's id in the query string must be ignored.
        var response = await http.GetAsync($"/Progress/WeightData?days=90&clientId={other}");
        var json = await JsonAsync(response);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var labels = json.GetProperty("labels").EnumerateArray().Select(e => e.GetString()).ToList();
        CollectionAssert.AreEqual(new[] { Today.AddDays(-90).ToString("yyyy-MM-dd"), Today.AddDays(-30).ToString("yyyy-MM-dd"), Today.AddDays(-1).ToString("yyyy-MM-dd") }, labels);
        Assert.AreEqual(3, json.GetProperty("weights").GetArrayLength());
        Assert.AreEqual(3, json.GetProperty("bmis").GetArrayLength());
        var categories = json.GetProperty("categories").EnumerateArray().Select(e => e.GetString()).ToList();
        CollectionAssert.AreEqual(new[] { "Overweight", "Normal", "Normal" }, categories);
        Assert.DoesNotContain("150", json.GetProperty("weights").GetRawText());
    }

    [TestMethod]
    [DataRow("45")]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("abc")]
    public async Task GivenInvalidDays_WhenWeightData_ThenBadRequestWithError(string days)
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c5a");
        using var http = SignedIn(factory, id);

        var response = await http.GetAsync($"/Progress/WeightData?days={days}");

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.IsTrue((await JsonAsync(response)).TryGetProperty("error", out _));
    }

    [TestMethod]
    public async Task GivenNoDays_WhenWeightData_ThenTheLast30DaysAreReturned()
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c5b");
        Seed(factory, Measurement(id, 45), Measurement(id, 10));
        using var http = SignedIn(factory, id);

        var json = await JsonAsync(await http.GetAsync("/Progress/WeightData"));

        Assert.AreEqual(1, json.GetProperty("labels").GetArrayLength());
    }

    // ---------- C6: weekly calories ----------

    [TestMethod]
    public async Task GivenTwoLogsInOneWeek_WhenWeeklyCaloriesData_ThenThatWeekIs500()
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c6a");
        var w1 = ValidWorkoutLog(); w1.ClientId = id; w1.LogDate = new DateOnly(2026, 11, 2); w1.CaloriesBurned = 200;
        var w2 = ValidWorkoutLog(); w2.ClientId = id; w2.LogDate = new DateOnly(2026, 11, 3); w2.CaloriesBurned = 300;
        Seed(factory, w1, w2);
        using var http = SignedIn(factory, id);

        var json = await JsonAsync(await http.GetAsync("/Progress/WeeklyCaloriesData"));

        var data = json.GetProperty("data").EnumerateArray().Select(e => e.GetInt32()).ToList();
        Assert.AreEqual(500, data[^1]);
        Assert.HasCount(json.GetProperty("labels").GetArrayLength(), data);
        Assert.AreEqual("02 Nov", json.GetProperty("labels")[data.Count - 1].GetString());
    }

    [TestMethod]
    public async Task GivenNoWorkoutLogs_WhenWeeklyCaloriesData_ThenArraysAreEmpty()
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c6b");
        using var http = SignedIn(factory, id);

        var json = await JsonAsync(await http.GetAsync("/Progress/WeeklyCaloriesData"));

        Assert.AreEqual(0, json.GetProperty("labels").GetArrayLength());
        Assert.AreEqual(0, json.GetProperty("data").GetArrayLength());
    }

    // ---------- C7: daily calories and bounds ----------

    [TestMethod]
    public async Task GivenPlanCoversSomeDays_WhenDailyCaloriesData_ThenTargetsAreNumbersOrNull()
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c7a");
        var trainer = await factory.CreateUserAsync("c7t@test.local", "Trainer@12345", AppRoles.Trainer);
        var meal = ValidMealLog(); meal.ClientId = id; meal.LogDate = Today; meal.Calories = 600;
        var plan = ValidDietPlan(); plan.ClientId = id; plan.TrainerId = trainer; plan.DailyCalorieTarget = 1800;
        plan.StartDate = Today.AddDays(-2); plan.EndDate = Today;
        Seed(factory, meal, plan);
        using var http = SignedIn(factory, id);

        var json = await JsonAsync(await http.GetAsync("/Progress/DailyCaloriesData"));

        var target = json.GetProperty("target");
        Assert.AreEqual(14, target.GetArrayLength());
        Assert.AreEqual(JsonValueKind.Null, target[0].ValueKind);
        Assert.AreEqual(1800, target[13].GetInt32());
        Assert.AreEqual(600, json.GetProperty("consumed")[13].GetInt32());
    }

    [TestMethod]
    public async Task GivenNoMeals_WhenDailyCaloriesData_ThenArraysAreEmpty()
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c7b");
        using var http = SignedIn(factory, id);

        var json = await JsonAsync(await http.GetAsync("/Progress/DailyCaloriesData"));

        Assert.AreEqual(0, json.GetProperty("labels").GetArrayLength());
    }

    [TestMethod]
    [DataRow("/Progress/WeeklyCaloriesData?weeks=0")]
    [DataRow("/Progress/WeeklyCaloriesData?weeks=53")]
    [DataRow("/Progress/DailyCaloriesData?days=0")]
    [DataRow("/Progress/DailyCaloriesData?days=91")]
    public async Task GivenOutOfBoundsRange_WhenCalorieData_ThenBadRequest(string url)
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c7c");
        using var http = SignedIn(factory, id);

        Assert.AreEqual(HttpStatusCode.BadRequest, (await http.GetAsync(url)).StatusCode);
    }

    // ---------- C8: access ----------

    [TestMethod]
    [DataRow("/Progress")]
    [DataRow("/Progress/WeightData")]
    [DataRow("/Progress/WeeklyCaloriesData")]
    [DataRow("/Progress/DailyCaloriesData")]
    public async Task OnlyClientsCanUseProgress(string path)
    {
        using var factory = NewFactory();

        using (var anonymous = factory.CreateTestClient())
        {
            var response = await anonymous.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, $"Anonymous on {path}");
            Assert.AreEqual("/Account/Login", response.Headers.Location!.AbsolutePath);
        }

        foreach (var role in new[] { AppRoles.Trainer, AppRoles.Administrator })
        {
            using var http = factory.CreateTestClient(role);
            var response = await http.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, $"{role} on {path}");
            Assert.AreEqual("/Error/AccessDenied", response.Headers.Location!.AbsolutePath, $"{role} on {path}");
        }

        var id = await NewClientAsync(factory, "c8");
        using var client = SignedIn(factory, id);
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode, $"Client on {path}");
    }

    // ---------- C9: page source ----------

    [GeneratedRegex("(?:src|href)\\s*=\\s*[\"']https?://", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalReference();

    [TestMethod]
    public async Task ProgressPage_LoadsNothingFromOutsideAndHasNoCiteFragments()
    {
        using var factory = NewFactory();
        var id = await NewClientAsync(factory, "c9");
        using var http = SignedIn(factory, id);

        var html = await (await http.GetAsync("/Progress")).Content.ReadAsStringAsync();

        Assert.IsFalse(ExternalReference().IsMatch(html), "The page must not reference an external host.");
        Assert.DoesNotContain("cdn.", html);
        Assert.DoesNotContain("[cite", html);
        Assert.Contains("/lib/chartjs/dist/chart.umd.js", html);
        Assert.Contains("/js/progress.js", html);
    }
}
