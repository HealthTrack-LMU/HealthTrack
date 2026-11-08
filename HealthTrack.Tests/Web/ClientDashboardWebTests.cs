using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HealthTrack.Tests.Web;

/// <summary>
/// The real Client dashboard page and the quick-log prefill (REQ-FUNC-2.1 to 2.6, BR-02). The page clock is fixed to
/// 2026-11-04 12:00 UTC; the log forms read the real date, so the prefill tests seed relative to DateTime.Today.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class ClientDashboardWebTests
{
    private const string Password = "Client@12345";
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = DateOnly.FromDateTime(new FixedTimeProvider(Now).GetLocalNow().DateTime);

    private static HealthTrackFactory NewFactory() => new() { Clock = new FixedTimeProvider(Now) };

    private static async Task<string> NewUserAsync(HealthTrackFactory f, string name, string role = AppRoles.Client) =>
        await f.CreateUserAsync($"{name}@test.local", Password, role);

    private static HttpClient As(HealthTrackFactory f, string userId, string role = AppRoles.Client)
    {
        var http = f.CreateTestClient(role);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    private static void Seed(HealthTrackFactory f, params object[] entities)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AddRange(entities);
        db.SaveChanges();
    }

    private static T Query<T>(HealthTrackFactory f, Func<ApplicationDbContext, T> work)
    {
        using var scope = f.Services.CreateScope();
        return work(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private static async Task<string> PageAsync(HttpClient http, string url = "/Dashboard/Client")
    {
        var response = await http.GetAsync(url);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, url);
        return await response.Content.ReadAsStringAsync();
    }

    private static int Count(string html, string needle) => html.Split(needle).Length - 1;

    private static Appointment Appt(string client, string provider, int hoursFromNow, AppointmentStatus status = AppointmentStatus.Approved) => new()
    {
        ClientId = client, ProviderId = provider, ReasonEnc = "enc-reason", Status = status,
        StartUtc = Now.UtcDateTime.AddHours(hoursFromNow), EndUtc = Now.UtcDateTime.AddHours(hoursFromNow + 1)
    };

    private static HealthMeasurement Measure(string client, int daysAgo, decimal kg, decimal cm = 175m) =>
        new() { ClientId = client, MeasuredOn = Today.AddDays(-daysAgo), WeightKg = kg, HeightCm = cm };

    // ---- isolation (BR-02) ----

    [TestMethod]
    public async Task Dashboard_ShowsOnlyTheSignedInClientsData()
    {
        using var factory = NewFactory();
        var a = await NewUserAsync(factory, "da");
        var b = await NewUserAsync(factory, "db");
        var trainer = await NewUserAsync(factory, "dt", AppRoles.Trainer);
        var encryption = factory.Services.GetRequiredService<IEncryptionService>();
        Seed(factory,
            Measure(a, 2, 71.5m), Measure(b, 2, 143.7m),
            Appt(a, trainer, 24), Appt(a, trainer, 48), Appt(b, trainer, 30), Appt(b, trainer, 31), Appt(b, trainer, 32),
            new WorkoutLog { ClientId = b, ExerciseName = "B-secret-lift", LogDate = Today.AddDays(-1), DurationMinutes = 30, CaloriesBurned = 7777 },
            new Notification { UserId = b, Type = NotificationType.Alert, Message = "B-secret-note", CreatedAt = Now.UtcDateTime },
            new Feedback { ClientId = b, TrainerId = trainer, MessageEnc = encryption.Encrypt("B-secret-feedback")!, CreatedAt = Now.UtcDateTime });
        using var http = As(factory, a);

        var html = await PageAsync(http);

        Assert.Contains("71.5", html);
        Assert.AreEqual(2, Count(html, "class=\"appt-item\""));
        foreach (var leak in new[] { "143.7", "7,777", "B-secret-note", "B-secret-feedback", "B-secret-lift" })
        {
            Assert.DoesNotContain(leak, html, $"Client B's data ({leak}) reached Client A's page.");
        }
    }

    // ---- rendering ----

    [TestMethod]
    public async Task Dashboard_RendersTiles_Chart_QuickLinks_AndNoSampleLeftovers()
    {
        using var factory = NewFactory();
        var id = await NewUserAsync(factory, "dr");
        Seed(factory, Measure(id, 2, 70m), new WorkoutLog { ClientId = id, ExerciseName = "Run", LogDate = Today.AddDays(-1), DurationMinutes = 30, CaloriesBurned = 300 });
        using var http = As(factory, id);

        var html = await PageAsync(http);

        foreach (var label in new[] { "Current weight", "BMI", "Calories burned (7 days)", "Calories today", "Today's plan",
                                      "Upcoming appointments", "Notifications", "Latest trainer feedback", "Weight, last 30 days" })
        {
            Assert.Contains(label, html);
        }
        Assert.Contains("22.9", html);
        Assert.Contains("Normal", html);
        Assert.IsTrue(Regex.IsMatch(html, @"Calories burned \(7 days\)</span>\s*<b class=""kpi-value"">300"), "300 kcal burned is not in its tile.");
        Assert.DoesNotContain("Sample data", html);
        Assert.DoesNotContain("wt-chart", html, "The hand-built SVG chart must be gone.");
        Assert.DoesNotContain("href=\"#\"", html);
        Assert.IsTrue(Regex.IsMatch(html, @"<canvas[^>]*id=""weight-chart""[^>]*role=""img""[^>]*aria-label=""[^""]+""|<canvas[^>]*role=""img""[^>]*aria-label=""[^""]+""[^>]*id=""weight-chart"""),
            "The chart canvas needs role=img and an aria-label.");
        Assert.Contains("data-weight-url=\"/Progress/WeightData?days=30\"", html);
        Assert.Contains("/lib/chartjs/dist/chart.umd.js", html);
        Assert.Contains("/js/client-dashboard.js", html);
        foreach (var link in new[] { "/WorkoutLogs/Create", "/MealLogs/Create", "/Measurements/Create" })
        {
            Assert.Contains($"href=\"{link}\"", html, $"Quick link {link} is missing.");
        }
    }

    [TestMethod]
    public async Task Dashboard_WithNothingYet_ShowsEveryEmptyState_AndNoZeroWeight()
    {
        using var factory = NewFactory();
        var id = await NewUserAsync(factory, "de");
        using var http = As(factory, id);

        var html = await PageAsync(http);

        foreach (var text in new[] { "No measurement yet", "No workout plan yet", "No diet plan yet", "No upcoming appointments",
                                     "Book an appointment", "No notifications yet.", "No feedback from your trainer yet.", "Latest trainer feedback" })
        {
            Assert.Contains(text, html);
        }
        Assert.Contains("href=\"/Measurements/Create\"", html);
        Assert.DoesNotContain("0.0 kg", html);
        Assert.DoesNotContain("NaN", html);
    }

    [TestMethod]
    public async Task Dashboard_TodaysPlan_HasLogLinksWithItemIds_AndATickForDoneItems()
    {
        using var factory = NewFactory();
        var id = await NewUserAsync(factory, "dp");
        var trainer = await NewUserAsync(factory, "dpt", AppRoles.Trainer);
        var plan = new WorkoutPlan { TrainerId = trainer, ClientId = id, Title = "Strength", IsActive = true, StartDate = Today.AddDays(-5), EndDate = Today.AddDays(5) };
        plan.Items.Add(new WorkoutPlanItem { DayOfWeek = Today.DayOfWeek, ExerciseName = "Squat", Sets = 3, Reps = 10 });
        plan.Items.Add(new WorkoutPlanItem { DayOfWeek = Today.DayOfWeek, ExerciseName = "Plank", DurationMinutes = 2 });
        var diet = new DietPlan { TrainerId = trainer, ClientId = id, Title = "Diet", DailyCalorieTarget = 2200, IsActive = true, StartDate = Today.AddDays(-5), EndDate = Today.AddDays(5) };
        diet.Items.Add(new DietPlanItem { MealType = MealType.Breakfast, Description = "Oats", Calories = 450 });
        diet.Items.Add(new DietPlanItem { MealType = MealType.Lunch, Description = "Rice", Calories = 700 });
        Seed(factory, plan, diet);
        var squat = plan.Items.Single(i => i.ExerciseName == "Squat").Id;
        var plank = plan.Items.Single(i => i.ExerciseName == "Plank").Id;
        var oats = diet.Items.Single(i => i.Description == "Oats").Id;
        var rice = diet.Items.Single(i => i.Description == "Rice").Id;
        Seed(factory,
            new WorkoutLog { ClientId = id, ExerciseName = "Squat", WorkoutPlanItemId = squat, LogDate = Today, DurationMinutes = 20, CaloriesBurned = 150 },
            new MealLog { ClientId = id, DietPlanItemId = oats, MealType = MealType.Breakfast, Description = "Oats", LogDate = Today, Calories = 450 });
        using var http = As(factory, id);

        var html = await PageAsync(http);

        Assert.Contains($"href=\"/WorkoutLogs/Create?workoutPlanItemId={plank}\"", html);
        Assert.Contains($"href=\"/MealLogs/Create?dietPlanItemId={rice}\"", html);
        Assert.DoesNotContain($"workoutPlanItemId={squat}\"", html, "A done item must not offer a Log button.");
        Assert.DoesNotContain($"dietPlanItemId={oats}\"", html, "A logged meal must not offer a Log button.");
        Assert.Contains("<span class=\"visually-hidden\">Done</span>", html);
        Assert.Contains("<span class=\"visually-hidden\">Logged</span>", html);
        Assert.Contains("2,200", html);
    }

    [TestMethod]
    public async Task Dashboard_WithSevenFutureAppointments_ListsOnlyTheNextFive()
    {
        using var factory = NewFactory();
        var id = await NewUserAsync(factory, "d7");
        var trainer = await NewUserAsync(factory, "d7t", AppRoles.Trainer);
        Seed(factory, Enumerable.Range(2, 7).Select(i => (object)Appt(id, trainer, i * 30)).ToArray());
        using var http = As(factory, id);

        var html = await PageAsync(http);

        Assert.AreEqual(5, Count(html, "class=\"appt-item\""));
    }

    // ---- notifications and feedback ----

    [TestMethod]
    public async Task Dashboard_Notifications_ShowTheUnreadCountAndTheLatestThree_Encoded_WithALink()
    {
        using var factory = NewFactory();
        var id = await NewUserAsync(factory, "dn");
        Notification N(string text, int minutesAgo) => new() { UserId = id, Type = NotificationType.Alert, Message = text, CreatedAt = Now.UtcDateTime.AddMinutes(-minutesAgo) };
        Seed(factory, N("note-oldest", 40), N("note-three", 30), N("note-two", 20), N("<b>note-one</b>", 10));
        using var http = As(factory, id);

        var html = await PageAsync(http);

        Assert.Contains("4 unread", html);
        Assert.Contains("note-three", html);
        Assert.Contains("note-two", html);
        Assert.Contains("&lt;b&gt;note-one&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>note-one</b>", html);
        Assert.DoesNotContain("note-oldest", html);
        Assert.Contains("href=\"/Notifications\"", html);
    }

    [TestMethod]
    public async Task Dashboard_Feedback_IsDecrypted_WithTheTrainersName_AndHtmlIsEncoded()
    {
        using var factory = NewFactory();
        var id = await NewUserAsync(factory, "df");
        var trainer = await NewUserAsync(factory, "dft", AppRoles.Trainer);
        var encryption = factory.Services.GetRequiredService<IEncryptionService>();
        Seed(factory,
            new Feedback { ClientId = id, TrainerId = trainer, MessageEnc = encryption.Encrypt("older feedback")!, CreatedAt = Now.UtcDateTime.AddDays(-3) },
            new Feedback { ClientId = id, TrainerId = trainer, MessageEnc = encryption.Encrypt("Keep going <script>alert(1)</script>")!, CreatedAt = Now.UtcDateTime.AddHours(-1) });
        using var http = As(factory, id);

        var html = await PageAsync(http);

        Assert.Contains("Keep going &lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.DoesNotContain("<script>alert(1)", html);
        Assert.DoesNotContain("older feedback", html);
        Assert.Contains("Test Trainer", html);
    }

    [TestMethod]
    public async Task Dashboard_CorruptedFeedback_StillRenders200_WithANeutralMessage_AndLogsAnError()
    {
        using var factory = NewFactory();
        var id = await NewUserAsync(factory, "dc");
        var trainer = await NewUserAsync(factory, "dct", AppRoles.Trainer);
        Seed(factory, new Feedback { ClientId = id, TrainerId = trainer, MessageEnc = "CORRUPTED-CIPHERTEXT-QQ", CreatedAt = Now.UtcDateTime });
        using var http = As(factory, id);

        var html = await PageAsync(http);

        Assert.Contains("cannot be displayed", html);
        Assert.DoesNotContain("CORRUPTED-CIPHERTEXT-QQ", html);
        Assert.DoesNotContain("EncryptionException", html);
        Assert.IsTrue(factory.Logs.Entries.Any(e => e.Level == LogLevel.Error && e.Category.Contains("FeedbackService")), "No error was logged.");
        Assert.IsFalse(factory.Logs.Entries.Any(e => e.Message.Contains("CORRUPTED-CIPHERTEXT-QQ")), "The ciphertext reached the log.");
    }

    // ---- chart data (REQ-FUNC-2.6) ----

    [TestMethod]
    public async Task WeightData_With3WeightsInThe30Days_Returns3PointsInDateOrder()
    {
        using var factory = NewFactory();
        var id = await NewUserAsync(factory, "dw");
        Seed(factory, Measure(id, 1, 70.2m), Measure(id, 20, 71m), Measure(id, 10, 70.6m), Measure(id, 45, 75m));
        using var http = As(factory, id);

        var json = JsonDocument.Parse(await (await http.GetAsync("/Progress/WeightData?days=30")).Content.ReadAsStringAsync()).RootElement;

        var labels = json.GetProperty("labels").EnumerateArray().Select(e => e.GetString()).ToList();
        CollectionAssert.AreEqual(new[] { Today.AddDays(-20).ToString("yyyy-MM-dd"), Today.AddDays(-10).ToString("yyyy-MM-dd"), Today.AddDays(-1).ToString("yyyy-MM-dd") }, labels);
        Assert.AreEqual(3, json.GetProperty("weights").GetArrayLength());
    }

    // ---- access ----

    [TestMethod]
    [DataRow(AppRoles.Trainer)]
    [DataRow(AppRoles.Administrator)]
    public async Task Dashboard_TrainerAndAdministrator_AreRefused(string role)
    {
        using var factory = NewFactory();
        using var http = factory.CreateTestClient(role);

        var response = await http.GetAsync("/Dashboard/Client");

        Assert.IsTrue(response.StatusCode == HttpStatusCode.Forbidden
            || (response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location!.PathAndQuery.StartsWith("/Error/AccessDenied", StringComparison.Ordinal)),
            $"Unexpected {response.StatusCode}");
    }

    [TestMethod]
    public async Task Dashboard_Anonymous_IsSentToLogin()
    {
        using var factory = NewFactory();
        using var http = factory.CreateTestClient();

        var response = await http.GetAsync("/Dashboard/Client");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    // ---- quick-log prefill (the log forms use the real date) ----

    private static readonly DateOnly RealToday = DateOnly.FromDateTime(DateTime.Today);

    private static WorkoutPlan RealWorkoutPlan(string client, string trainer, bool active, int endInDays, string exercise, int? minutes)
    {
        var plan = new WorkoutPlan { TrainerId = trainer, ClientId = client, Title = "Plan", IsActive = active, StartDate = RealToday.AddDays(-20), EndDate = RealToday.AddDays(endInDays) };
        plan.Items.Add(new WorkoutPlanItem { DayOfWeek = RealToday.DayOfWeek, ExerciseName = exercise, DurationMinutes = minutes });
        return plan;
    }

    private static bool OptionSelected(string html, int id) =>
        Regex.IsMatch(html, $@"<option[^>]*\bselected\b[^>]*value=""{id}""|<option[^>]*value=""{id}""[^>]*\bselected\b");

    [TestMethod]
    public async Task WorkoutCreate_WithAnOfferedItem_PrefillsAndPreselectsIt()
    {
        using var factory = NewFactory();
        var id = await NewUserAsync(factory, "pw");
        var trainer = await NewUserAsync(factory, "pwt", AppRoles.Trainer);
        var plan = RealWorkoutPlan(id, trainer, true, 20, "Prefill Squat", 25);
        Seed(factory, plan);
        var itemId = plan.Items.Single().Id;
        using var http = As(factory, id);

        var html = await PageAsync(http, $"/WorkoutLogs/Create?workoutPlanItemId={itemId}");

        Assert.Contains("Prefill Squat", html);
        Assert.Contains("value=\"25\"", html);
        Assert.IsTrue(OptionSelected(html, itemId), "The plan item is not pre-selected.");
    }

    [TestMethod]
    public async Task WorkoutCreate_WithSomeoneElsesExpiredOrUnknownItem_GivesTheBlankForm_WithNoError()
    {
        using var factory = NewFactory();
        var me = await NewUserAsync(factory, "pw2");
        var other = await NewUserAsync(factory, "pw2o");
        var trainer = await NewUserAsync(factory, "pw2t", AppRoles.Trainer);
        var theirs = RealWorkoutPlan(other, trainer, true, 20, "Their Secret Move", 10);
        var expired = RealWorkoutPlan(me, trainer, true, -1, "Expired Move", 10);
        var archived = RealWorkoutPlan(me, trainer, false, 20, "Archived Move", 10);
        Seed(factory, theirs, expired, archived);
        using var http = As(factory, me);

        foreach (var id in new[] { theirs.Items.Single().Id, expired.Items.Single().Id, archived.Items.Single().Id, 987654 })
        {
            var html = await PageAsync(http, $"/WorkoutLogs/Create?workoutPlanItemId={id}");

            foreach (var leak in new[] { "Their Secret Move", "Expired Move", "Archived Move" })
            {
                Assert.DoesNotContain(leak, html, $"Item {id} leaked {leak}.");
            }
            Assert.IsFalse(OptionSelected(html, id), $"Item {id} was pre-selected.");
            Assert.IsFalse(FormHelper.HasFieldError(html, "WorkoutPlanItemId"), "An error message was shown for a bad id.");
        }

        var junk = await PageAsync(http, "/WorkoutLogs/Create?workoutPlanItemId=abc");
        Assert.IsFalse(FormHelper.HasFieldError(junk, "WorkoutPlanItemId"));
    }

    [TestMethod]
    public async Task MealCreate_WithAnOfferedItem_PrefillsTypeDescriptionAndCalories()
    {
        using var factory = NewFactory();
        var id = await NewUserAsync(factory, "pm");
        var trainer = await NewUserAsync(factory, "pmt", AppRoles.Trainer);
        var diet = new DietPlan { TrainerId = trainer, ClientId = id, Title = "Diet", DailyCalorieTarget = 2000, IsActive = true, StartDate = RealToday.AddDays(-5), EndDate = RealToday.AddDays(5) };
        diet.Items.Add(new DietPlanItem { MealType = MealType.Lunch, Description = "Prefill Rice Bowl", Calories = 640 });
        Seed(factory, diet);
        var itemId = diet.Items.Single().Id;
        using var http = As(factory, id);

        var html = await PageAsync(http, $"/MealLogs/Create?dietPlanItemId={itemId}");

        Assert.Contains("Prefill Rice Bowl", html);
        Assert.Contains("value=\"640\"", html);
        Assert.IsTrue(OptionSelected(html, itemId), "The plan item is not pre-selected.");
        Assert.IsTrue(Regex.IsMatch(html, @"<option[^>]*\bselected\b[^>]*>Lunch</option>|<option[^>]*value=""Lunch""[^>]*\bselected\b|<option[^>]*\bselected\b[^>]*value=""2""|<option[^>]*value=""2""[^>]*\bselected\b"),
            "The meal type is not Lunch.");
    }

    [TestMethod]
    public async Task MealCreate_WithSomeoneElsesOrUnknownItem_GivesTheBlankForm()
    {
        using var factory = NewFactory();
        var me = await NewUserAsync(factory, "pm2");
        var other = await NewUserAsync(factory, "pm2o");
        var trainer = await NewUserAsync(factory, "pm2t", AppRoles.Trainer);
        var diet = new DietPlan { TrainerId = trainer, ClientId = other, Title = "Diet", DailyCalorieTarget = 2000, IsActive = true, StartDate = RealToday.AddDays(-5), EndDate = RealToday.AddDays(5) };
        diet.Items.Add(new DietPlanItem { MealType = MealType.Dinner, Description = "Their Secret Dinner", Calories = 555 });
        Seed(factory, diet);
        using var http = As(factory, me);

        foreach (var id in new[] { diet.Items.Single().Id, 987654 })
        {
            var html = await PageAsync(http, $"/MealLogs/Create?dietPlanItemId={id}");

            Assert.DoesNotContain("Their Secret Dinner", html);
            Assert.IsFalse(OptionSelected(html, id));
            Assert.IsFalse(FormHelper.HasFieldError(html, "DietPlanItemId"));
        }
    }

    [TestMethod]
    [DataRow(AppRoles.Trainer, "/WorkoutLogs/Create?workoutPlanItemId=1")]
    [DataRow(AppRoles.Administrator, "/WorkoutLogs/Create?workoutPlanItemId=1")]
    [DataRow(AppRoles.Trainer, "/MealLogs/Create?dietPlanItemId=1")]
    [DataRow(AppRoles.Administrator, "/MealLogs/Create?dietPlanItemId=1")]
    public async Task Create_WithAnItemId_StillRefusesNonClients(string role, string url)
    {
        using var factory = NewFactory();
        using var http = factory.CreateTestClient(role);

        var response = await http.GetAsync(url);

        Assert.AreNotEqual(HttpStatusCode.OK, response.StatusCode);
    }
}
