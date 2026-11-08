using System.Net;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-NF-USAB-4.2 and REQ-NF-SEC-3.4 for Component 5: every plan-row field shows its error inline,
// rows added in the browser and the "Add" dialogs carry the same client-side validation attributes as the
// full-page forms, and Edit/Delete links stay tidy. These are markup tests: JavaScript is not run here.
[TestClass]
[TestCategory("Database")]
public sealed class PlanLogUiMarkupTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    private static string D(DateOnly d) => d.ToString("yyyy-MM-dd");

    private sealed class World : IDisposable
    {
        public HealthTrackFactory F { get; } = new();
        public string Client { get; private set; } = "";
        public string Trainer { get; private set; } = "";

        public static async Task<World> CreateAsync()
        {
            var w = new World();
            w.Client = await w.F.CreateUserAsync("ui-client@test.local", "Str0ng!Pass", AppRoles.Client);
            w.Trainer = await w.F.CreateUserAsync("ui-trainer@test.local", "Str0ng!Pass", AppRoles.Trainer);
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

        public async Task<int> CountAsync(Func<ApplicationDbContext, Task<int>> count)
        {
            using var scope = F.Services.CreateScope();
            return await count(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
        }

        public void Dispose() => F.Dispose();
    }

    private static List<KeyValuePair<string, string>> WorkoutForm(string client, params KeyValuePair<string, string>[] row) =>
    [
        new("ClientId", client), new("Title", "Legs"), new("StartDate", D(Today)), new("EndDate", D(Today.AddDays(7))),
        new("Items[0].DayOfWeek", "Monday"), new("Items[0].ExerciseName", "Squats"), new("Items[0].Reps", "10"), .. row
    ];

    private static List<KeyValuePair<string, string>> DietForm(string client, params KeyValuePair<string, string>[] row) =>
    [
        new("ClientId", client), new("Title", "Cut"), new("DailyCalorieTarget", "2000"), new("StartDate", D(Today)), new("EndDate", D(Today.AddDays(7))),
        new("Items[0].MealType", "Breakfast"), new("Items[0].Description", "Oats"), new("Items[0].Calories", "300"), .. row
    ];

    // The text between the tags of the element with the given opening tag (first match).
    private static string Section(string html, string open, string close)
    {
        var m = Regex.Match(html, Regex.Escape(open) + ".*?" + Regex.Escape(close), RegexOptions.Singleline);
        Assert.IsTrue(m.Success, $"{open} not found in the page.");
        return m.Value;
    }

    // ================= A. Inline error spans on plan rows =================

    [TestMethod]
    [DataRow("ProteinG")]
    [DataRow("CarbsG")]
    [DataRow("FatG")]
    public async Task GivenAMacroOver1000_WhenADietPlanIsPosted_ThenTheErrorShowsBesideThatFieldAndNothingIsSaved(string field)
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var response = await FormHelper.PostFormAsync(http, "/DietPlans/Create", "/DietPlans/Create", DietForm(w.Client, KeyValuePair.Create($"Items[0].{field}", "1001")));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), $@"Items\[0\]\.{field}"));
        Assert.AreEqual(0, await w.CountAsync(db => db.DietPlans.CountAsync(p => p.TrainerId == w.Trainer)));
    }

    [TestMethod]
    public async Task GivenNotesOf501Characters_WhenAWorkoutPlanIsPosted_ThenTheErrorShowsBesideTheNotesAndNothingIsSaved()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var response = await FormHelper.PostFormAsync(http, "/WorkoutPlans/Create", "/WorkoutPlans/Create", WorkoutForm(w.Client, KeyValuePair.Create("Items[0].Notes", new string('n', 501))));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), @"Items\[0\]\.Notes"));
        Assert.AreEqual(0, await w.CountAsync(db => db.WorkoutPlans.CountAsync(p => p.TrainerId == w.Trainer)));
    }

    // ================= B. Added rows carry client-side validation =================

    [TestMethod]
    public async Task GivenTheCreateWorkoutPlanPage_WhenItIsRendered_ThenTheNewRowTemplateCarriesValidationAttributesAndSpans()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var html = await http.GetStringAsync("/WorkoutPlans/Create");
        var template = Section(html, "<template id=\"rowTemplate\">", "</template>");

        StringAssert.Contains(template, "name=\"Items[0].ExerciseName\"");
        foreach (var token in new[]
                 {
                     "data-val-required", "data-val-length-max=\"100\"",
                     "data-val-range-max=\"100\" data-val-range-min=\"1\"",     // Sets
                     "data-val-range-max=\"1000\" data-val-range-min=\"1\"",    // Reps
                     "data-val-range-max=\"600\" data-val-range-min=\"1\"",     // Minutes
                     "data-val-length-max=\"500\"",                             // Notes
                     "data-valmsg-for=\"Items[0].ExerciseName\"", "data-valmsg-for=\"Items[0].Sets\"",
                     "data-valmsg-for=\"Items[0].Reps\"", "data-valmsg-for=\"Items[0].DurationMinutes\"",
                     "data-valmsg-for=\"Items[0].Notes\"", "data-valmsg-for=\"Items[0].DayOfWeek\"",
                     "data-valmsg-for=\"Items[0]\"", "data-row-error"           // the row-level reps-or-minutes span
                 })
        {
            StringAssert.Contains(template, token);
        }
    }

    [TestMethod]
    public async Task GivenTheCreateDietPlanPage_WhenItIsRendered_ThenTheNewRowTemplateCarriesValidationAttributesAndSpans()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var html = await http.GetStringAsync("/DietPlans/Create");
        var template = Section(html, "<template id=\"rowTemplate\">", "</template>");

        StringAssert.Contains(template, "name=\"Items[0].Description\"");
        foreach (var token in new[]
                 {
                     "data-val-required", "data-val-length-max=\"300\"",
                     "data-val-range-max=\"5000\" data-val-range-min=\"0\"",    // Calories
                     "data-val-range-max=\"1000\" data-val-range-min=\"0\"",    // macros
                     "data-valmsg-for=\"Items[0].Description\"", "data-valmsg-for=\"Items[0].Calories\"",
                     "data-valmsg-for=\"Items[0].ProteinG\"", "data-valmsg-for=\"Items[0].CarbsG\"",
                     "data-valmsg-for=\"Items[0].FatG\"", "data-valmsg-for=\"Items[0].MealType\""
                 })
        {
            StringAssert.Contains(template, token);
        }
    }

    // ================= C. The "Add" dialogs validate on the client =================

    [TestMethod]
    public async Task GivenTheMeasurementsPage_WhenItIsRendered_ThenTheDialogCarriesTheWeightRangeAndAnInlineSpan()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Client, w.Client);

        var dialog = Section(await http.GetStringAsync("/Measurements"), "<dialog id=\"measurement-dialog\"", "</dialog>");

        foreach (var token in new[]
                 {
                     "data-val-range-min=\"20\"", "data-val-range-max=\"500\"", "data-valmsg-for=\"WeightKg\"",
                     "data-val-range-min=\"50\"", "data-val-range-max=\"250\"", "data-valmsg-for=\"HeightCm\"",
                     "data-val-range-min=\"30\"", "data-val-range-max=\"220\"", "data-valmsg-for=\"RestingHeartRate\"",
                     "data-valmsg-for=\"Systolic\"", "data-valmsg-for=\"Diastolic\"",
                     "data-val-notinfuture", "data-valmsg-for=\"MeasuredOn\"", "data-val-required"
                 })
        {
            StringAssert.Contains(dialog, token);
        }
    }

    [TestMethod]
    public async Task GivenTheWorkoutLogsPage_WhenItIsRendered_ThenTheDialogCarriesTheRangesDefaultsAndSpans()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Client, w.Client);

        var dialog = Section(await http.GetStringAsync("/WorkoutLogs"), "<dialog id=\"workout-dialog\"", "</dialog>");

        foreach (var token in new[]
                 {
                     "data-val-range-min=\"1\"", "data-val-range-max=\"600\"", "data-valmsg-for=\"DurationMinutes\"",
                     "data-val-range-max=\"5000\"", "data-valmsg-for=\"CaloriesBurned\"",
                     "data-valmsg-for=\"ExerciseName\"", "data-valmsg-for=\"LogDate\"", "data-val-notinfuture",
                     "value=\"45\"", "value=\"350\"", "No plan item", "data-dialog-close", "action=\"/WorkoutLogs/Create\""
                 })
        {
            StringAssert.Contains(dialog, token);
        }
    }

    [TestMethod]
    public async Task GivenTheMealLogsPage_WhenItIsRendered_ThenTheDialogCarriesTheRangesDefaultsAndSpans()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Client, w.Client);

        var dialog = Section(await http.GetStringAsync("/MealLogs"), "<dialog id=\"meal-dialog\"", "</dialog>");

        foreach (var token in new[]
                 {
                     "data-val-range-max=\"5000\"", "data-valmsg-for=\"Calories\"", "value=\"450\"",
                     "data-val-length-max=\"300\"", "data-valmsg-for=\"Description\"",
                     "data-valmsg-for=\"LogDate\"", "data-valmsg-for=\"MealType\"", "data-val-notinfuture",
                     "No plan item", "action=\"/MealLogs/Create\""
                 })
        {
            StringAssert.Contains(dialog, token);
        }
    }

    // ================= D. Tidy Edit/Delete links =================

    [TestMethod]
    [DataRow("WorkoutLogs")]
    [DataRow("MealLogs")]
    [DataRow("Measurements")]
    public async Task GivenPageOneOrNoFilter_WhenTheListIsRendered_ThenEditAndDeleteDoNotCarryPageButPageTwoIsKept(string path)
    {
        using var w = await World.CreateAsync();
        await SeedRowsAsync(w, path, 11);
        using var http = w.As(AppRoles.Client, w.Client);

        var plain = await http.GetStringAsync($"/{path}");
        var pageTwo = await http.GetStringAsync($"/{path}?page=2");
        var editForm = await http.GetStringAsync($"/{path}/Edit/{await FirstIdAsync(w, path)}");

        Assert.IsFalse(Regex.IsMatch(plain, $@"/{path}/(Edit|Delete)/\d+[^""]*page="), "page must be omitted on page 1");
        Assert.IsTrue(Regex.IsMatch(pageTwo, $@"/{path}/Edit/\d+\?page=2"), "page 2 is kept on Edit");
        Assert.IsTrue(Regex.IsMatch(pageTwo, $@"/{path}/Delete/\d+\?page=2"), "page 2 is kept on Delete");
        Assert.IsFalse(Regex.IsMatch(editForm, $@"action=""/{path}/Edit/\d+[^""]*page="""), "the Edit form action omits page 1");
    }

    private static async Task SeedRowsAsync(World w, string path, int count)
    {
        using var scope = w.F.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        for (var i = 0; i < count; i++)
        {
            var d = Today.AddDays(-i);
            switch (path)
            {
                case "WorkoutLogs": db.WorkoutLogs.Add(new WorkoutLog { ClientId = w.Client, LogDate = d, ExerciseName = "Run", DurationMinutes = 30, CaloriesBurned = 100 }); break;
                case "MealLogs": db.MealLogs.Add(new MealLog { ClientId = w.Client, LogDate = d, Description = "Meal", Calories = 300 }); break;
                default: db.HealthMeasurements.Add(new HealthMeasurement { ClientId = w.Client, MeasuredOn = d, WeightKg = 70, HeightCm = 170 }); break;
            }
        }

        await db.SaveChangesAsync();
    }

    private static Task<int> FirstIdAsync(World w, string path) =>
        w.CountAsync(async db => path switch
        {
            "WorkoutLogs" => await db.WorkoutLogs.Where(l => l.ClientId == w.Client).Select(l => l.Id).FirstAsync(),
            "MealLogs" => await db.MealLogs.Where(l => l.ClientId == w.Client).Select(l => l.Id).FirstAsync(),
            _ => await db.HealthMeasurements.Where(l => l.ClientId == w.Client).Select(l => l.Id).FirstAsync()
        });
}
