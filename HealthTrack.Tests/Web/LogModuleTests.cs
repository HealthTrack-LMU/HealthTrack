using System.Net;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// Component 5, logs (REQ-FUNC-5.5 to 5.9, BR-07): the three log pages share the same rules, so most tests
// run once per page (workout logs, meal logs, measurements) through the real web pipeline and database.
[TestClass]
[TestCategory("Database")]
public sealed class LogModuleTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    private const string Workouts = "WorkoutLogs";
    private const string Meals = "MealLogs";
    private const string Measures = "Measurements";

    // ---- per-page description ----

    private sealed record Kind(string Created, string Updated, string Deleted, string EmptyRange);

    private static Kind KindOf(string path) => path switch
    {
        Workouts => new("Workout logged.", "Workout updated.", "Workout deleted.", "No workouts in this date range."),
        Meals => new("Meal logged.", "Meal updated.", "Meal deleted.", "No meals in this date range."),
        _ => new("Measurement saved.", "Measurement updated.", "Measurement deleted.", "No measurements in this date range.")
    };

    private static string D(DateOnly d) => d.ToString("yyyy-MM-dd");

    // A valid form for the page. Replace one field with With() to make it invalid.
    private static List<KeyValuePair<string, string>> ValidForm(string path, DateOnly date) => path switch
    {
        Workouts => [new("LogDate", D(date)), new("ExerciseName", "Run"), new("DurationMinutes", "30"), new("CaloriesBurned", "200")],
        Meals => [new("LogDate", D(date)), new("MealType", "Breakfast"), new("Description", "Oats"), new("Calories", "300")],
        _ => [new("MeasuredOn", D(date)), new("WeightKg", "70"), new("HeightCm", "170")]
    };

    // The page's date field name, and one field that can be broken, with a bad value.
    private static string DateField(string path) => path switch { Workouts => "LogDate", Meals => "LogDate", _ => "MeasuredOn" };

    private static (string Field, string Bad) BreakIt(string path) => path switch
    {
        Workouts => ("DurationMinutes", "0"),
        Meals => ("Calories", "6000"),
        _ => ("WeightKg", "900")
    };

    private static List<KeyValuePair<string, string>> With(List<KeyValuePair<string, string>> form, string key, string? value)
    {
        var copy = form.Where(f => f.Key != key).ToList();
        if (value is not null) copy.Add(new(key, value));
        return copy;
    }

    // ---- world ----

    private sealed class World : IDisposable
    {
        public HealthTrackFactory F { get; } = new();
        public string Client { get; private set; } = "";

        public static async Task<World> CreateAsync(string email = "lm-client@test.local")
        {
            var w = new World();
            w.Client = await w.F.CreateUserAsync(email, "Str0ng!Pass", AppRoles.Client);
            return w;
        }

        public HttpClient As(string userId, string role = AppRoles.Client)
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

        // Adds one row per date straight to the database, for the given client.
        public Task SeedAsync(string path, IEnumerable<DateOnly> dates, string? clientId = null) =>
            RunAsync(async db =>
            {
                var id = clientId ?? Client;
                foreach (var d in dates)
                {
                    switch (path)
                    {
                        case Workouts:
                            db.WorkoutLogs.Add(new WorkoutLog { ClientId = id, LogDate = d, ExerciseName = "Run", DurationMinutes = 30, CaloriesBurned = 100 });
                            break;
                        case Meals:
                            db.MealLogs.Add(new MealLog { ClientId = id, LogDate = d, Description = "Meal", Calories = 300 });
                            break;
                        default:
                            db.HealthMeasurements.Add(new HealthMeasurement { ClientId = id, MeasuredOn = d, WeightKg = 70, HeightCm = 170 });
                            break;
                    }
                }

                return await db.SaveChangesAsync();
            });

        public Task<int> CountAsync(string path, string? clientId = null) =>
            RunAsync(db =>
            {
                var id = clientId ?? Client;
                return path switch
                {
                    Workouts => db.WorkoutLogs.CountAsync(l => l.ClientId == id),
                    Meals => db.MealLogs.CountAsync(l => l.ClientId == id),
                    _ => db.HealthMeasurements.CountAsync(l => l.ClientId == id)
                };
            });

        // Ids of the client's rows, newest first.
        public Task<List<int>> IdsAsync(string path) =>
            RunAsync(db => path switch
            {
                Workouts => db.WorkoutLogs.Where(l => l.ClientId == Client).OrderByDescending(l => l.LogDate).Select(l => l.Id).ToListAsync(),
                Meals => db.MealLogs.Where(l => l.ClientId == Client).OrderByDescending(l => l.LogDate).Select(l => l.Id).ToListAsync(),
                _ => db.HealthMeasurements.Where(l => l.ClientId == Client).OrderByDescending(l => l.MeasuredOn).Select(l => l.Id).ToListAsync()
            });

        public void Dispose() => F.Dispose();
    }

    private static Task<HttpResponseMessage> Post(HttpClient http, string path, string url, List<KeyValuePair<string, string>> form) =>
        FormHelper.PostFormAsync(http, $"/{path}/Create", url, form);

    private static async Task<string> Follow(HttpClient http, HttpResponseMessage redirect)
    {
        Assert.AreEqual(HttpStatusCode.Redirect, redirect.StatusCode);
        return await (await http.GetAsync(redirect.Headers.Location!)).Content.ReadAsStringAsync();
    }

    private static int Rows(string html) => Regex.Matches(html, "class=\"log-row\"").Count;

    // ================= A. Over-posting guard: Edit redisplay keeps pointing at Edit =================

    [TestMethod]
    [DataRow(Workouts)]
    [DataRow(Meals)]
    [DataRow(Measures)]
    public async Task GivenInvalidEditPost_WhenFormIsRedisplayed_ThenItStillPostsToEditNotCreate(string path)
    {
        using var w = await World.CreateAsync();
        await w.SeedAsync(path, [Today]);
        var id = (await w.IdsAsync(path)).Single();
        using var http = w.As(w.Client);
        var (field, bad) = BreakIt(path);

        var response = await Post(http, path, $"/{path}/Edit/{id}", With(ValidForm(path, Today), field, bad));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        StringAssert.Contains(html, $"action=\"/{path}/Edit/{id}");
        Assert.DoesNotContain($"action=\"/{path}/Create", html);
    }

    // ================= B. Success messages show after the redirect =================

    [TestMethod]
    [DataRow(Workouts)]
    [DataRow(Meals)]
    [DataRow(Measures)]
    public async Task GivenCreateUpdateDelete_WhenRedirected_ThenTheListShowsTheSuccessMessage(string path)
    {
        using var w = await World.CreateAsync();
        var kind = KindOf(path);
        using var http = w.As(w.Client);

        var create = await Post(http, path, $"/{path}/Create", ValidForm(path, Today));
        StringAssert.Contains(await Follow(http, create), kind.Created);

        var id = (await w.IdsAsync(path)).Single();
        var update = await Post(http, path, $"/{path}/Edit/{id}", ValidForm(path, Today));
        StringAssert.Contains(await Follow(http, update), kind.Updated);

        var delete = await Post(http, path, $"/{path}/Delete/{id}", []);
        StringAssert.Contains(await Follow(http, delete), kind.Deleted);
    }

    // ================= C. Meal type must be a defined value =================

    [TestMethod]
    public async Task GivenUndefinedMealType_WhenLoggingAMeal_ThenInlineErrorAndNothingSaved()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(w.Client);

        var response = await Post(http, Meals, "/MealLogs/Create", With(ValidForm(Meals, Today), "MealType", "99"));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "MealType"));
        Assert.AreEqual(0, await w.CountAsync(Meals));
    }

    // ================= D. Filter is kept after Edit and Delete =================

    [TestMethod]
    [DataRow(Workouts)]
    [DataRow(Meals)]
    [DataRow(Measures)]
    public async Task GivenAFilteredPage_WhenARowIsDeleted_ThenTheUserReturnsToTheSameFilteredPage(string path)
    {
        using var w = await World.CreateAsync();
        await w.SeedAsync(path, Enumerable.Range(0, 12).Select(i => Today.AddDays(-i)));   // 12 rows = 2 pages
        var ids = await w.IdsAsync(path);
        using var http = w.As(w.Client);
        var query = $"from={D(Today.AddDays(-11))}&to={D(Today)}&page=2";

        var response = await Post(http, path, $"/{path}/Delete/{ids[11]}?{query}", []);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual($"/{path}?{query}", response.Headers.Location!.OriginalString);
    }

    [TestMethod]
    [DataRow(Workouts)]
    [DataRow(Meals)]
    [DataRow(Measures)]
    public async Task GivenTheOnlyRowOnTheLastPage_WhenItIsDeleted_ThenThePreviousValidPageIsShown(string path)
    {
        using var w = await World.CreateAsync();
        await w.SeedAsync(path, Enumerable.Range(0, 11).Select(i => Today.AddDays(-i)));   // page 2 holds one row
        var ids = await w.IdsAsync(path);
        using var http = w.As(w.Client);

        var response = await Post(http, path, $"/{path}/Delete/{ids[10]}?page=2", []);

        Assert.AreEqual(10, Rows(await Follow(http, response)));
    }

    [TestMethod]
    [DataRow(Workouts)]
    [DataRow(Meals)]
    [DataRow(Measures)]
    public async Task GivenNoFilterOrABadOne_WhenEditedOrDeleted_ThenTheyReturnToThePlainList(string path)
    {
        using var w = await World.CreateAsync();
        await w.SeedAsync(path, [Today, Today.AddDays(-1)]);
        var ids = await w.IdsAsync(path);
        using var http = w.As(w.Client);

        var plain = await Post(http, path, $"/{path}/Delete/{ids[0]}", []);
        // A bad date, a bad page and an attempted URL are ignored: only dates and ints are carried.
        var edit = await Post(http, path, $"/{path}/Edit/{ids[1]}?from=garbage&page=x&returnUrl=https://evil.example/", ValidForm(path, Today));

        Assert.AreEqual($"/{path}", plain.Headers.Location!.OriginalString);
        Assert.AreEqual(HttpStatusCode.Redirect, edit.StatusCode);
        Assert.AreEqual($"/{path}", edit.Headers.Location!.OriginalString);
    }

    [TestMethod]
    [DataRow(Workouts)]
    [DataRow(Meals)]
    [DataRow(Measures)]
    public async Task GivenAFilteredList_WhenOpeningEdit_ThenTheEditLinkAndFormCarryTheFilter(string path)
    {
        using var w = await World.CreateAsync();
        await w.SeedAsync(path, [Today]);
        var id = (await w.IdsAsync(path)).Single();
        using var http = w.As(w.Client);
        var from = D(Today.AddDays(-3));

        var list = await http.GetStringAsync($"/{path}?from={from}");
        var form = await http.GetStringAsync($"/{path}/Edit/{id}?from={from}&page=1");

        StringAssert.Contains(list, $"/{path}/Edit/{id}?from={from}");
        StringAssert.Contains(list, $"/{path}/Delete/{id}?from={from}");
        StringAssert.Contains(form, $"action=\"/{path}/Edit/{id}?from={from}");
    }

    // ================= E. Workout logs =================

    [TestMethod]
    public async Task GivenAWorkoutLog_WhenEdited_ThenChangesAreSavedNotesAreEncryptedAndEditShowsThemDecrypted()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(w.Client);
        await Post(http, Workouts, "/WorkoutLogs/Create", [.. ValidForm(Workouts, Today), new("Notes", "first note")]);
        var id = (await w.IdsAsync(Workouts)).Single();

        var form = With(With(ValidForm(Workouts, Today), "DurationMinutes", "45"), "ExerciseName", "Row");
        form.Add(new("Notes", "Felt stronger"));
        var response = await Post(http, Workouts, $"/WorkoutLogs/Edit/{id}", form);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var log = await w.RunAsync(db => db.WorkoutLogs.AsNoTracking().SingleAsync(l => l.Id == id));
        Assert.AreEqual(45, log.DurationMinutes);
        Assert.AreEqual("Row", log.ExerciseName);
        Assert.IsFalse(string.IsNullOrEmpty(log.NotesEnc));
        Assert.DoesNotContain("Felt stronger", log.NotesEnc!);
        StringAssert.Contains(await http.GetStringAsync($"/WorkoutLogs/Edit/{id}"), "Felt stronger");
    }

    [TestMethod]
    public async Task GivenAWorkoutLog_WhenDeleted_ThenItIsGone()
    {
        using var w = await World.CreateAsync();
        await w.SeedAsync(Workouts, [Today]);
        var id = (await w.IdsAsync(Workouts)).Single();
        using var http = w.As(w.Client);

        await Post(http, Workouts, $"/WorkoutLogs/Delete/{id}", []);

        Assert.AreEqual(0, await w.CountAsync(Workouts));
    }

    [TestMethod]
    [DataRow(Workouts, "LogDate")]
    [DataRow(Meals, "LogDate")]
    [DataRow(Measures, "MeasuredOn")]
    public async Task GivenBlankDate_WhenSubmitted_ThenErrorAndNothingIsSaved(string path, string field)
    {
        using var w = await World.CreateAsync();
        using var http = w.As(w.Client);

        var response = await Post(http, path, $"/{path}/Create", With(ValidForm(path, Today), field, ""));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), field));
        Assert.AreEqual(0, await w.CountAsync(path));
    }

    [TestMethod]
    [DataRow(Workouts, "LogDate")]
    [DataRow(Meals, "LogDate")]
    [DataRow(Measures, "MeasuredOn")]
    public async Task GivenFutureDate_WhenSubmittedThroughTheForm_ThenErrorAndNothingIsSaved(string path, string field)
    {
        using var w = await World.CreateAsync();
        using var http = w.As(w.Client);

        var response = await Post(http, path, $"/{path}/Create", With(ValidForm(path, Today), field, D(Today.AddDays(2))));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), field));
        Assert.AreEqual(0, await w.CountAsync(path));
    }

    [TestMethod]
    [DataRow("-1")]
    [DataRow("5001")]
    public async Task GivenCaloriesBurnedOutOfRange_WhenSubmittedThroughTheForm_ThenErrorAndNothingIsSaved(string calories)
    {
        using var w = await World.CreateAsync();
        using var http = w.As(w.Client);

        var response = await Post(http, Workouts, "/WorkoutLogs/Create", With(ValidForm(Workouts, Today), "CaloriesBurned", calories));

        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "CaloriesBurned"));
        Assert.AreEqual(0, await w.CountAsync(Workouts));
    }

    // ================= E. Meal logs =================

    [TestMethod]
    public async Task GivenAMealLog_WhenEditedAndDeleted_ThenChangesAreSavedAndThenItIsGone()
    {
        using var w = await World.CreateAsync();
        await w.SeedAsync(Meals, [Today]);
        var id = (await w.IdsAsync(Meals)).Single();
        using var http = w.As(w.Client);

        var edit = await Post(http, Meals, $"/MealLogs/Edit/{id}", With(With(ValidForm(Meals, Today), "Description", "Porridge"), "Calories", "450"));

        Assert.AreEqual(HttpStatusCode.Redirect, edit.StatusCode);
        var meal = await w.RunAsync(db => db.MealLogs.AsNoTracking().SingleAsync(l => l.Id == id));
        Assert.AreEqual("Porridge", meal.Description);
        Assert.AreEqual(450, meal.Calories);

        await Post(http, Meals, $"/MealLogs/Delete/{id}", []);
        Assert.AreEqual(0, await w.CountAsync(Meals));
    }

    [TestMethod]
    public async Task GivenDescriptionOf301Characters_WhenSubmittedThroughTheForm_ThenErrorAndNothingIsSaved()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(w.Client);

        var response = await Post(http, Meals, "/MealLogs/Create", With(ValidForm(Meals, Today), "Description", new string('x', 301)));

        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "Description"));
        Assert.AreEqual(0, await w.CountAsync(Meals));
    }

    // ================= E. Measurements =================

    [TestMethod]
    [DataRow("HeightCm", "49.9", "HeightCm")]
    [DataRow("HeightCm", "250.1", "HeightCm")]
    [DataRow("WeightKg", "19.9", "WeightKg")]
    [DataRow("WeightKg", "500.1", "WeightKg")]
    [DataRow("RestingHeartRate", "29", "RestingHeartRate")]
    [DataRow("RestingHeartRate", "221", "RestingHeartRate")]
    public async Task GivenAMeasurementOutOfRange_WhenSubmittedThroughTheForm_ThenErrorBesideTheFieldAndNothingIsSaved(string field, string value, string errorOn)
    {
        using var w = await World.CreateAsync();
        using var http = w.As(w.Client);

        var response = await Post(http, Measures, "/Measurements/Create", With(ValidForm(Measures, Today), field, value));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), errorOn));
        Assert.AreEqual(0, await w.CountAsync(Measures));
    }

    [TestMethod]
    [DataRow("20.0")]
    [DataRow("20")]
    public async Task GivenWeightAtTheLowerLimit_WhenSubmittedThroughTheForm_ThenItIsAccepted(string weight)
    {
        using var w = await World.CreateAsync();
        using var http = w.As(w.Client);

        var response = await Post(http, Measures, "/Measurements/Create", With(ValidForm(Measures, Today), "WeightKg", weight));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual(1, await w.CountAsync(Measures));
    }

    [TestMethod]
    [DataRow("Systolic", "120")]
    [DataRow("Diastolic", "80")]
    public async Task GivenOnlyOneBloodPressureValue_WhenSubmittedThroughTheForm_ThenErrorAndNothingIsSaved(string field, string value)
    {
        using var w = await World.CreateAsync();
        using var http = w.As(w.Client);

        var response = await Post(http, Measures, "/Measurements/Create", [.. ValidForm(Measures, Today), new(field, value)]);

        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), field));
        Assert.AreEqual(0, await w.CountAsync(Measures));
    }

    [TestMethod]
    public async Task GivenSystolicNotAboveDiastolic_WhenSubmittedThroughTheForm_ThenErrorBesideSystolicAndNothingIsSaved()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(w.Client);

        var response = await Post(http, Measures, "/Measurements/Create", [.. ValidForm(Measures, Today), new("Systolic", "80"), new("Diastolic", "90")]);

        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "Systolic"));
        Assert.AreEqual(0, await w.CountAsync(Measures));
    }

    [TestMethod]
    public async Task GivenAMeasurementWithBloodPressureAndHeartRate_WhenViewedEditedAndCleared_ThenValuesAreDecryptedShownAndNulledOnClear()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(w.Client);
        await Post(http, Measures, "/Measurements/Create", [.. ValidForm(Measures, Today), new("Systolic", "120"), new("Diastolic", "80"), new("RestingHeartRate", "62")]);
        var id = (await w.IdsAsync(Measures)).Single();

        var list = await http.GetStringAsync("/Measurements");
        var editPage = await http.GetStringAsync($"/Measurements/Edit/{id}");
        StringAssert.Contains(list, "120/80");
        StringAssert.Contains(list, "62 bpm");
        foreach (var v in new[] { "120", "80", "62" }) StringAssert.Contains(editPage, $"value=\"{v}\"");

        var clear = await Post(http, Measures, $"/Measurements/Edit/{id}", ValidForm(Measures, Today));

        Assert.AreEqual(HttpStatusCode.Redirect, clear.StatusCode);
        var row = await w.RunAsync(db => db.HealthMeasurements.AsNoTracking().SingleAsync(m => m.Id == id));
        Assert.IsNull(row.BloodPressureEnc);
        Assert.IsNull(row.HeartRateEnc);
        StringAssert.Contains(await http.GetStringAsync("/Measurements"), "<td>-</td>");
    }

    [TestMethod]
    public async Task GivenAMeasurement_WhenEditedAndDeleted_ThenChangesAreSavedAndThenItIsGone()
    {
        using var w = await World.CreateAsync();
        await w.SeedAsync(Measures, [Today]);
        var id = (await w.IdsAsync(Measures)).Single();
        using var http = w.As(w.Client);

        await Post(http, Measures, $"/Measurements/Edit/{id}", With(ValidForm(Measures, Today), "WeightKg", "72.5"));
        Assert.AreEqual(72.5m, await w.RunAsync(db => db.HealthMeasurements.Where(m => m.Id == id).Select(m => m.WeightKg).SingleAsync()));

        await Post(http, Measures, $"/Measurements/Delete/{id}", []);
        Assert.AreEqual(0, await w.CountAsync(Measures));
    }

    // ================= E. Plan links on edit (REQ-FUNC-5.9) =================

    // Creates a trainer and a plan item for the client. Archived plans stay linked to their logs.
    private static async Task<(int WorkoutItem, int DietItem)> SeedPlansAsync(World w, string clientId, bool active, string trainerEmail)
    {
        var trainer = await w.F.CreateUserAsync(trainerEmail, "Str0ng!Pass", AppRoles.Trainer);
        return await w.RunAsync(async db =>
        {
            var workout = new WorkoutPlan
            {
                TrainerId = trainer, ClientId = clientId, Title = "W", IsActive = active,
                StartDate = Today.AddDays(-3), EndDate = Today.AddDays(30),
                Items = { new WorkoutPlanItem { DayOfWeek = Today.DayOfWeek, ExerciseName = "Squats" } }
            };
            var diet = new DietPlan
            {
                TrainerId = trainer, ClientId = clientId, Title = "D", IsActive = active, DailyCalorieTarget = 2000,
                StartDate = Today.AddDays(-3), EndDate = Today.AddDays(30),
                Items = { new DietPlanItem { MealType = MealType.Breakfast, Description = "Oats", Calories = 400 } }
            };
            db.WorkoutPlans.Add(workout);
            db.DietPlans.Add(diet);
            await db.SaveChangesAsync();
            return (workout.Items.Single().Id, diet.Items.Single().Id);
        });
    }

    [TestMethod]
    public async Task GivenALogLinkedToAnArchivedPlan_WhenEdited_ThenTheLinkIsKeptAndTheEditSaves()
    {
        using var w = await World.CreateAsync();
        var (workoutItem, dietItem) = await SeedPlansAsync(w, w.Client, active: false, "lm-trainer1@test.local");
        await w.RunAsync(async db =>
        {
            db.WorkoutLogs.Add(new WorkoutLog { ClientId = w.Client, LogDate = Today, ExerciseName = "Squats", DurationMinutes = 30, CaloriesBurned = 100, WorkoutPlanItemId = workoutItem });
            db.MealLogs.Add(new MealLog { ClientId = w.Client, LogDate = Today, Description = "Oats", Calories = 300, DietPlanItemId = dietItem });
            return await db.SaveChangesAsync();
        });
        var workoutId = (await w.IdsAsync(Workouts)).Single();
        var mealId = (await w.IdsAsync(Meals)).Single();
        using var http = w.As(w.Client);

        var workout = await Post(http, Workouts, $"/WorkoutLogs/Edit/{workoutId}", [.. With(ValidForm(Workouts, Today), "DurationMinutes", "55"), new("WorkoutPlanItemId", workoutItem.ToString())]);
        var meal = await Post(http, Meals, $"/MealLogs/Edit/{mealId}", [.. With(ValidForm(Meals, Today), "Calories", "350"), new("DietPlanItemId", dietItem.ToString())]);

        Assert.AreEqual(HttpStatusCode.Redirect, workout.StatusCode);
        Assert.AreEqual(HttpStatusCode.Redirect, meal.StatusCode);
        var savedWorkout = await w.RunAsync(db => db.WorkoutLogs.AsNoTracking().SingleAsync(l => l.Id == workoutId));
        var savedMeal = await w.RunAsync(db => db.MealLogs.AsNoTracking().SingleAsync(l => l.Id == mealId));
        Assert.AreEqual(55, savedWorkout.DurationMinutes);
        Assert.AreEqual(workoutItem, savedWorkout.WorkoutPlanItemId);
        Assert.AreEqual(350, savedMeal.Calories);
        Assert.AreEqual(dietItem, savedMeal.DietPlanItemId);
    }

    [TestMethod]
    public async Task GivenAnotherClientsPlanItem_WhenALogIsEditedToLinkIt_ThenItIsRejectedAndTheLogIsUnchanged()
    {
        using var w = await World.CreateAsync();
        var other = await w.F.CreateUserAsync("lm-other@test.local", "Str0ng!Pass", AppRoles.Client);
        var (otherWorkoutItem, otherDietItem) = await SeedPlansAsync(w, other, active: true, "lm-trainer2@test.local");
        await w.SeedAsync(Workouts, [Today]);
        await w.SeedAsync(Meals, [Today]);
        var workoutId = (await w.IdsAsync(Workouts)).Single();
        var mealId = (await w.IdsAsync(Meals)).Single();
        using var http = w.As(w.Client);

        var workout = await Post(http, Workouts, $"/WorkoutLogs/Edit/{workoutId}", [.. With(ValidForm(Workouts, Today), "DurationMinutes", "99"), new("WorkoutPlanItemId", otherWorkoutItem.ToString())]);
        var meal = await Post(http, Meals, $"/MealLogs/Edit/{mealId}", [.. With(ValidForm(Meals, Today), "Calories", "999"), new("DietPlanItemId", otherDietItem.ToString())]);

        Assert.AreEqual(HttpStatusCode.OK, workout.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, meal.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await workout.Content.ReadAsStringAsync(), "WorkoutPlanItemId"));
        Assert.IsTrue(FormHelper.HasFieldError(await meal.Content.ReadAsStringAsync(), "DietPlanItemId"));
        var savedWorkout = await w.RunAsync(db => db.WorkoutLogs.AsNoTracking().SingleAsync(l => l.Id == workoutId));
        var savedMeal = await w.RunAsync(db => db.MealLogs.AsNoTracking().SingleAsync(l => l.Id == mealId));
        Assert.AreEqual(30, savedWorkout.DurationMinutes);
        Assert.IsNull(savedWorkout.WorkoutPlanItemId);
        Assert.AreEqual(300, savedMeal.Calories);
        Assert.IsNull(savedMeal.DietPlanItemId);
    }

    // ================= E. Filters and paging (REQ-FUNC-5.8) =================

    [TestMethod]
    [DataRow(Workouts)]
    [DataRow(Meals)]
    [DataRow(Measures)]
    public async Task GivenTwelveRows_WhenFilteringOrPaging_ThenOnlyMatchingRowsAreShownAndBadPagesAreClamped(string path)
    {
        using var w = await World.CreateAsync();
        await w.SeedAsync(path, Enumerable.Range(0, 12).Select(i => Today.AddDays(-i)));
        using var http = w.As(w.Client);

        Assert.AreEqual(5, Rows(await http.GetStringAsync($"/{path}?from={D(Today.AddDays(-4))}")), "only from");
        Assert.AreEqual(7, Rows(await http.GetStringAsync($"/{path}?to={D(Today.AddDays(-5))}")), "only to");
        Assert.AreEqual(10, Rows(await http.GetStringAsync($"/{path}?page=0")), "page 0");
        Assert.AreEqual(10, Rows(await http.GetStringAsync($"/{path}?page=-5")), "page -5");
        Assert.AreEqual(2, Rows(await http.GetStringAsync($"/{path}?page=999")), "page 999 is the last page");
    }

    [TestMethod]
    [DataRow(Workouts)]
    [DataRow(Meals)]
    [DataRow(Measures)]
    public async Task GivenFromLaterThanTo_WhenListing_ThenTheFriendlyEmptyMessageIsShownWithoutAnError(string path)
    {
        using var w = await World.CreateAsync();
        await w.SeedAsync(path, [Today]);
        using var http = w.As(w.Client);

        var response = await http.GetAsync($"/{path}?from={D(Today)}&to={D(Today.AddDays(-5))}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(0, Rows(html));
        StringAssert.Contains(html, KindOf(path).EmptyRange);
    }

    // ================= E. Scoping and roles =================

    [TestMethod]
    [DataRow(Workouts)]
    [DataRow(Meals)]
    [DataRow(Measures)]
    public async Task GivenTwoClients_WhenOneOpensTheList_ThenOnlyTheirOwnRowsAreShown(string path)
    {
        using var w = await World.CreateAsync();
        var other = await w.F.CreateUserAsync("lm-b@test.local", "Str0ng!Pass", AppRoles.Client);
        await w.SeedAsync(path, [Today]);
        await w.SeedAsync(path, [Today, Today.AddDays(-1), Today.AddDays(-2)], other);
        using var http = w.As(w.Client);

        Assert.AreEqual(1, Rows(await http.GetStringAsync($"/{path}")));
    }

    [TestMethod]
    [DataRow(Workouts, AppRoles.Trainer)]
    [DataRow(Workouts, AppRoles.Administrator)]
    [DataRow(Meals, AppRoles.Trainer)]
    [DataRow(Meals, AppRoles.Administrator)]
    [DataRow(Measures, AppRoles.Trainer)]
    [DataRow(Measures, AppRoles.Administrator)]
    public async Task GivenATrainerOrAdministrator_WhenTheyOpenALogPage_ThenAccessIsDenied(string path, string role)
    {
        using var w = await World.CreateAsync();
        using var http = w.F.CreateTestClient(role);

        var response = await http.GetAsync($"/{path}");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        StringAssert.EndsWith(response.Headers.Location!.OriginalString.Split('?')[0], "/Error/AccessDenied");
    }
}
