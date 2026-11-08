using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>
/// The Trainer's read-only client detail page, its chart feeds and the feedback flow (REQ-FUNC-3.2 to 3.4, 8.2,
/// REQ-NF-SEC-3.3, 3.10, BR-03, BR-08). The page clock is fixed to 2026-11-04 12:00 UTC.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class TrainerClientWebTests
{
    private const string Password = "Trainer@12345";
    private const string ViewedAction = "TrainerViewedClient";
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = DateOnly.FromDateTime(new FixedTimeProvider(Now).GetLocalNow().DateTime);

    private sealed record World(HealthTrackFactory F, string Trainer, string Client, string Stranger) : IDisposable
    {
        public void Dispose() => F.Dispose();
    }

    private static async Task<World> WorldAsync()
    {
        var f = new HealthTrackFactory { Clock = new FixedTimeProvider(Now) };
        var trainer = await f.CreateUserAsync("p5-t@test.local", Password, AppRoles.Trainer);
        var client = await f.CreateUserAsync("p5-c@test.local", Password, AppRoles.Client);
        var stranger = await f.CreateUserAsync("p5-s@test.local", Password, AppRoles.Client);
        Edit(f, db => db.Users.Single(u => u.Id == client).TrainerId = trainer);
        return new World(f, trainer, client, stranger);
    }

    private static HttpClient As(HealthTrackFactory f, string userId, string role = AppRoles.Trainer)
    {
        var http = f.CreateTestClient(role);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    private static void Edit(HealthTrackFactory f, Action<ApplicationDbContext> work)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        work(db);
        db.SaveChanges();
    }

    private static T Read<T>(HealthTrackFactory f, Func<ApplicationDbContext, T> work)
    {
        using var scope = f.Services.CreateScope();
        return work(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private static string Enc(HealthTrackFactory f, string text) => f.Services.GetRequiredService<IEncryptionService>().Encrypt(text)!;

    // Counted for this test's own Trainer and Client only: the demo seed holds rows of its own.
    private static int ViewRows(World w) => Read(w.F, db => db.AuditLogs.Count(a => a.Action == ViewedAction && a.UserId == w.Trainer));
    private static int FeedbackRows(World w) => Read(w.F, db => db.Feedbacks.Count(f => f.TrainerId == w.Trainer || f.ClientId == w.Client || f.ClientId == w.Stranger));

    // Forbid goes through the cookie scheme: 302 to /Error/AccessDenied, which renders the 403 page.
    private static async Task<bool> IsDeniedAsync(HealthTrackFactory f, HttpResponseMessage first)
    {
        if (first.StatusCode != HttpStatusCode.Redirect || first.Headers.Location!.AbsolutePath != "/Error/AccessDenied") return false;
        using var plain = f.CreateTestClient();
        return (await plain.GetAsync(first.Headers.Location)).StatusCode == HttpStatusCode.Forbidden;
    }

    private static async Task<string> PageAsync(HttpClient http, string url)
    {
        var response = await http.GetAsync(url);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, url);
        return await response.Content.ReadAsStringAsync();
    }

    private static Task<HttpResponseMessage> PostFeedback(HttpClient http, string clientId, string message, bool withToken = true) =>
        FormHelper.PostFormAsync(http, "/Manage", $"/Trainer/Client/{clientId}/Feedback", [new("Message", message)], withToken);

    // ---- the uniform 403 (BR-03) ----

    [TestMethod]
    public async Task Unassigned_AndUnknownClients_GetTheSame403_OnEveryRoute_WithNoAuditRowAndNoFeedbackRow()
    {
        using var w = await WorldAsync();
        Edit(w.F, db => db.Add(new HealthMeasurement { ClientId = w.Stranger, MeasuredOn = Today, WeightKg = 143.7m, HeightCm = 175m }));
        using var http = As(w.F, w.Trainer);

        foreach (var id in new[] { w.Stranger, "no-such-user" })
        {
            foreach (var url in new[] { $"/Trainer/Client/{id}", $"/Trainer/Client/{id}/WeightData?days=30",
                                        $"/Trainer/Client/{id}/WeeklyCaloriesData?weeks=8", $"/Trainer/Client/{id}/DailyCaloriesData?days=14" })
            {
                var response = await http.GetAsync(url);
                Assert.IsTrue(await IsDeniedAsync(w.F, response), $"{url} was not denied with the 403 page.");
                Assert.DoesNotContain("143.7", await response.Content.ReadAsStringAsync());
            }

            var post = await PostFeedback(http, id, "hello");
            Assert.IsTrue(await IsDeniedAsync(w.F, post), $"Feedback POST for {id} was not denied.");
        }

        Assert.AreEqual(0, ViewRows(w));
        Assert.AreEqual(0, FeedbackRows(w));
        Assert.AreEqual(0, Read(w.F, db => db.Notifications.Count(n => n.UserId == w.Stranger)));
    }

    [TestMethod]
    [DataRow(AppRoles.Client)]
    [DataRow(AppRoles.Administrator)]
    public async Task ClientsAndAdministrators_GetA403_OnEveryNewRoute(string role)
    {
        using var w = await WorldAsync();
        using var http = role == AppRoles.Client ? As(w.F, w.Client, role) : w.F.CreateTestClient(role);

        foreach (var url in new[] { $"/Trainer/Client/{w.Client}", $"/Trainer/Client/{w.Client}/WeightData", $"/Trainer/Client/{w.Client}/WeeklyCaloriesData",
                                    $"/Trainer/Client/{w.Client}/DailyCaloriesData" })
        {
            Assert.IsTrue(await IsDeniedAsync(w.F, await http.GetAsync(url)), $"{role} on {url}");
        }

        Assert.IsTrue(await IsDeniedAsync(w.F, await PostFeedback(http, w.Client, "hello")), $"{role} on the feedback POST");
        Assert.AreEqual(0, FeedbackRows(w));
        Assert.AreEqual(0, ViewRows(w));
    }

    [TestMethod]
    public async Task Anonymous_IsSentToLogin_OnEveryNewRoute()
    {
        using var w = await WorldAsync();
        using var http = w.F.CreateTestClient();

        foreach (var url in new[] { $"/Trainer/Client/{w.Client}", $"/Trainer/Client/{w.Client}/WeightData" })
        {
            var response = await http.GetAsync(url);
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Account/Login", response.Headers.Location!.PathAndQuery);
        }
    }

    // ---- the page ----

    [TestMethod]
    public async Task Page_ShowsTheClientsData_ReadOnly_WithTheFeedbackCard_AndOneAuditRowPerLoad()
    {
        using var w = await WorldAsync();
        Edit(w.F, db => db.AddRange(
            new WorkoutLog { ClientId = w.Client, ExerciseName = "Back squat", LogDate = Today.AddDays(-1), DurationMinutes = 45, CaloriesBurned = 320, NotesEnc = Enc(w.F, "Felt strong today") },
            new MealLog { ClientId = w.Client, MealType = MealType.Lunch, Description = "Chicken bowl", LogDate = Today, Calories = 640 },
            new HealthMeasurement { ClientId = w.Client, MeasuredOn = Today, WeightKg = 70m, HeightCm = 175m, BloodPressureEnc = Enc(w.F, "118/76"), HeartRateEnc = Enc(w.F, "62") }));
        using var http = As(w.F, w.Trainer);

        var html = await PageAsync(http, $"/Trainer/Client/{w.Client}");

        foreach (var text in new[] { "Test Client", "Back squat", "Felt strong today", "Chicken bowl", "640", "118/76", "22.9", "Normal", "Adherence" })
        {
            Assert.Contains(text, html);
        }
        Assert.Contains("id=\"feedback\"", html);
        Assert.Contains("Feedback history", html);
        Assert.Contains("/WorkoutPlans/Create?clientId=" + w.Client, html);
        Assert.Contains("/DietPlans/Create?clientId=" + w.Client, html);
        Assert.IsFalse(Regex.IsMatch(html, @"/(Edit|Delete)\b|>\s*(Edit|Delete)\s*<", RegexOptions.IgnoreCase), "The page must be read-only.");
        Assert.AreEqual(1, ViewRows(w));

        await PageAsync(http, $"/Trainer/Client/{w.Client}");
        Assert.AreEqual(2, ViewRows(w), "Each page load is one row.");
    }

    [TestMethod]
    public async Task Paging_AndJsonFeeds_AddNoAuditRows()
    {
        using var w = await WorldAsync();
        Edit(w.F, db => db.AddRange(Enumerable.Range(1, 25).Select(i =>
            new WorkoutLog { ClientId = w.Client, ExerciseName = $"W{i:00}", LogDate = Today.AddDays(-i), DurationMinutes = 20, CaloriesBurned = 100 })));
        using var http = As(w.F, w.Trainer);

        var first = await PageAsync(http, $"/Trainer/Client/{w.Client}");
        var second = await PageAsync(http, $"/Trainer/Client/{w.Client}?workoutPage=2");
        await http.GetAsync($"/Trainer/Client/{w.Client}/WeightData?days=30");
        await http.GetAsync($"/Trainer/Client/{w.Client}/WeeklyCaloriesData");
        await http.GetAsync($"/Trainer/Client/{w.Client}/DailyCaloriesData");

        Assert.Contains("W01", first);
        Assert.DoesNotContain("W11", first);
        Assert.Contains("W11", second);
        Assert.Contains("workoutPage=2", first);
        Assert.AreEqual(1, ViewRows(w));
    }

    [TestMethod]
    public async Task Page_EncodesUserText_AndShowsUnavailableForUnreadableNotes()
    {
        using var w = await WorldAsync();
        Edit(w.F, db =>
        {
            db.Users.Single(u => u.Id == w.Client).FullName = "<script>alert(1)</script>";
            db.AddRange(
                new WorkoutLog { ClientId = w.Client, ExerciseName = "<b>bold move</b>", LogDate = Today, DurationMinutes = 20, CaloriesBurned = 100, NotesEnc = Enc(w.F, "<img src=x onerror=alert(2)>") },
                new WorkoutLog { ClientId = w.Client, ExerciseName = "Broken notes", LogDate = Today.AddDays(-1), DurationMinutes = 20, CaloriesBurned = 100, NotesEnc = "CORRUPTED-CIPHERTEXT-QQ" });
        });
        using var http = As(w.F, w.Trainer);

        var html = await PageAsync(http, $"/Trainer/Client/{w.Client}");

        Assert.DoesNotContain("<script>alert(1)", html);
        Assert.DoesNotContain("<b>bold move</b>", html);
        Assert.DoesNotContain("<img src=x", html);
        Assert.Contains("&lt;script&gt;alert(1)", html);
        Assert.Contains("Unavailable", html);
        Assert.DoesNotContain("CORRUPTED-CIPHERTEXT-QQ", html);
    }

    [TestMethod]
    public async Task Page_OfADeactivatedAssignedClient_IsViewable_WithBadge_AndNoPlanShortcuts()
    {
        using var w = await WorldAsync();
        Edit(w.F, db => db.Users.Single(u => u.Id == w.Client).IsActive = false);
        using var http = As(w.F, w.Trainer);

        var html = await PageAsync(http, $"/Trainer/Client/{w.Client}");

        Assert.Contains("Deactivated", html);
        Assert.DoesNotContain("/WorkoutPlans/Create?clientId=", html);
    }

    [TestMethod]
    public async Task Page_HasTheChartMarkup_AndTheLocalChartScripts_AndNoHtmlRaw()
    {
        using var w = await WorldAsync();
        using var http = As(w.F, w.Trainer);

        var html = await PageAsync(http, $"/Trainer/Client/{w.Client}");

        Assert.Contains($"data-weight-url=\"/Trainer/Client/{w.Client}/WeightData\"", html);
        Assert.Contains($"data-weekly-url=\"/Trainer/Client/{w.Client}/WeeklyCaloriesData\"", html);
        Assert.Contains($"data-daily-url=\"/Trainer/Client/{w.Client}/DailyCaloriesData\"", html);
        Assert.Contains("/lib/chartjs/dist/chart.umd.js", html);
        Assert.Contains("/js/progress.js", html);
        Assert.IsTrue(Regex.IsMatch(html, @"<canvas[^>]*id=""weight-chart""[^>]*role=""img""[^>]*aria-label=""[^""]+"""));
        Assert.DoesNotContain("cdn", html, StringComparison.OrdinalIgnoreCase);
    }

    // ---- chart feeds ----

    [TestMethod]
    public async Task WeightData_AcceptsOnly30_90_365_AndReturnsOnlyThisClientsRows()
    {
        using var w = await WorldAsync();
        Edit(w.F, db => db.AddRange(
            new HealthMeasurement { ClientId = w.Client, MeasuredOn = Today.AddDays(-20), WeightKg = 71m, HeightCm = 175m },
            new HealthMeasurement { ClientId = w.Client, MeasuredOn = Today.AddDays(-5), WeightKg = 70m, HeightCm = 175m },
            new HealthMeasurement { ClientId = w.Client, MeasuredOn = Today.AddDays(-60), WeightKg = 80m, HeightCm = 175m },
            new HealthMeasurement { ClientId = w.Stranger, MeasuredOn = Today.AddDays(-2), WeightKg = 143.7m, HeightCm = 175m }));
        using var http = As(w.F, w.Trainer);

        var ok = await http.GetAsync($"/Trainer/Client/{w.Client}/WeightData?days=30");
        var json = JsonDocument.Parse(await ok.Content.ReadAsStringAsync()).RootElement;

        Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode);
        var labels = json.GetProperty("labels").EnumerateArray().Select(e => e.GetString()).ToList();
        CollectionAssert.AreEqual(new[] { Today.AddDays(-20).ToString("yyyy-MM-dd"), Today.AddDays(-5).ToString("yyyy-MM-dd") }, labels);
        Assert.DoesNotContain("143.7", json.GetProperty("weights").GetRawText());
        Assert.AreEqual(3, JsonDocument.Parse(await (await http.GetAsync($"/Trainer/Client/{w.Client}/WeightData?days=90")).Content.ReadAsStringAsync())
            .RootElement.GetProperty("labels").GetArrayLength());
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"/Trainer/Client/{w.Client}/WeightData?days=365")).StatusCode);

        foreach (var bad in new[] { "45", "0", "-1", "abc", "7" })
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, (await http.GetAsync($"/Trainer/Client/{w.Client}/WeightData?days={bad}")).StatusCode, bad);
        }
    }

    [TestMethod]
    public async Task WeeklyAndDailyFeeds_ValidateTheirRanges_AndReturnShapesTheScriptReads()
    {
        using var w = await WorldAsync();
        Edit(w.F, db => db.AddRange(
            new WorkoutLog { ClientId = w.Client, ExerciseName = "Run", LogDate = Today, DurationMinutes = 20, CaloriesBurned = 250 },
            new MealLog { ClientId = w.Client, MealType = MealType.Lunch, Description = "Meal", LogDate = Today, Calories = 500 }));
        using var http = As(w.F, w.Trainer);

        var weekly = JsonDocument.Parse(await (await http.GetAsync($"/Trainer/Client/{w.Client}/WeeklyCaloriesData")).Content.ReadAsStringAsync()).RootElement;
        var daily = JsonDocument.Parse(await (await http.GetAsync($"/Trainer/Client/{w.Client}/DailyCaloriesData")).Content.ReadAsStringAsync()).RootElement;

        Assert.IsTrue(weekly.TryGetProperty("labels", out _) && weekly.TryGetProperty("data", out _));
        Assert.IsTrue(daily.TryGetProperty("consumed", out _) && daily.TryGetProperty("target", out _));
        Assert.AreEqual(HttpStatusCode.BadRequest, (await http.GetAsync($"/Trainer/Client/{w.Client}/WeeklyCaloriesData?weeks=0")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await http.GetAsync($"/Trainer/Client/{w.Client}/WeeklyCaloriesData?weeks=53")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await http.GetAsync($"/Trainer/Client/{w.Client}/DailyCaloriesData?days=91")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await http.GetAsync($"/Trainer/Client/{w.Client}/DailyCaloriesData?days=abc")).StatusCode);
    }

    // ---- feedback flow ----

    [TestMethod]
    public async Task Feedback_EndToEnd_StoresCiphertext_NotifiesTheClient_ShowsInHistoryAndOnTheClientDashboard()
    {
        using var w = await WorldAsync();
        using var trainer = As(w.F, w.Trainer);
        const string message = "Great consistency <b>this week</b> ZZ-E2E-FEEDBACK";

        var response = await PostFeedback(trainer, w.Client, message);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual($"/Trainer/Client/{w.Client}#feedback", response.Headers.Location!.OriginalString);
        var row = Read(w.F, db => db.Feedbacks.Single(f => f.ClientId == w.Client && f.TrainerId == w.Trainer));
        Assert.DoesNotContain("ZZ-E2E-FEEDBACK", row.MessageEnc);
        Assert.AreEqual(message, w.F.Services.GetRequiredService<IEncryptionService>().Decrypt(row.MessageEnc));
        var alert = Read(w.F, db => db.Notifications.Single(n => n.UserId == w.Client));
        Assert.AreEqual(NotificationType.Alert, alert.Type);
        Assert.IsFalse(alert.IsRead);
        Assert.DoesNotContain("ZZ-E2E-FEEDBACK", alert.Message);
        Assert.AreEqual(1, Read(w.F, db => db.AuditLogs.Count(a => a.Action == "TrainerSentFeedback" && a.UserId == w.Trainer)));

        var page = await PageAsync(trainer, response.Headers.Location.OriginalString.Replace("#feedback", ""));
        Assert.Contains("Feedback sent", page);
        Assert.Contains("Great consistency &lt;b&gt;this week&lt;/b&gt; ZZ-E2E-FEEDBACK", page);
        Assert.DoesNotContain("<b>this week</b>", page);

        using var client = As(w.F, w.Client, AppRoles.Client);
        Assert.Contains("ZZ-E2E-FEEDBACK", await PageAsync(client, "/Dashboard/Client"));
        Assert.Contains("left feedback on your progress", await PageAsync(client, "/Notifications"));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("    ")]
    public async Task Feedback_EmptyOrWhitespace_RedirectsBackWithAnError_AndSavesNothing(string message)
    {
        using var w = await WorldAsync();
        using var http = As(w.F, w.Trainer);

        var response = await PostFeedback(http, w.Client, message);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual($"/Trainer/Client/{w.Client}#feedback", response.Headers.Location!.OriginalString);
        Assert.AreEqual(0, FeedbackRows(w));
        Assert.AreEqual(0, Read(w.F, db => db.Notifications.Count(n => n.UserId == w.Client)));
        var page = await PageAsync(http, $"/Trainer/Client/{w.Client}");
        Assert.Contains("Please write a message.", page);
    }

    [TestMethod]
    public async Task Feedback_1001Characters_IsRejected_TheDraftIsKept_And1000IsAccepted()
    {
        using var w = await WorldAsync();
        using var http = As(w.F, w.Trainer);
        var tooLong = new string('x', 1001);

        var rejected = await PostFeedback(http, w.Client, tooLong);
        var page = await PageAsync(http, $"/Trainer/Client/{w.Client}");

        Assert.AreEqual(HttpStatusCode.Redirect, rejected.StatusCode);
        Assert.AreEqual(0, FeedbackRows(w));
        Assert.Contains("at most 1000 characters", page);
        Assert.Contains(tooLong, page);   // the entered text is kept in the box

        var accepted = await PostFeedback(http, w.Client, new string('y', 1000));
        Assert.AreEqual(HttpStatusCode.Redirect, accepted.StatusCode);
        Assert.AreEqual(1, FeedbackRows(w));
    }

    // The service is the single validation authority: it trims first, so 1000 characters plus surrounding spaces is accepted.
    [TestMethod]
    public async Task Feedback_1000CharactersPlusSurroundingSpaces_IsAccepted_ThroughTheRealPost()
    {
        using var w = await WorldAsync();
        using var http = As(w.F, w.Trainer);
        var message = "   " + new string('z', 1000) + "   \r\n";

        var response = await PostFeedback(http, w.Client, message);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var row = Read(w.F, db => db.Feedbacks.Single(f => f.ClientId == w.Client && f.TrainerId == w.Trainer));
        Assert.AreEqual(new string('z', 1000), w.F.Services.GetRequiredService<IEncryptionService>().Decrypt(row.MessageEnc));
        var page = await PageAsync(http, $"/Trainer/Client/{w.Client}");
        Assert.DoesNotContain("id=\"feedback-error\"", page);
    }

    [TestMethod]
    public void SendFeedbackViewModel_HasNoLengthAttribute_BecauseTheServiceDecides()
    {
        var message = typeof(HealthTrack.ViewModels.SendFeedbackViewModel).GetProperty(nameof(HealthTrack.ViewModels.SendFeedbackViewModel.Message))!;

        Assert.IsNull(System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.ComponentModel.DataAnnotations.StringLengthAttribute>(message));
        Assert.IsNotNull(System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.ComponentModel.DataAnnotations.RequiredAttribute>(message));
    }

    [TestMethod]
    public async Task Feedback_WithoutAnAntiforgeryToken_IsRejected()
    {
        using var w = await WorldAsync();
        using var http = As(w.F, w.Trainer);

        var response = await PostFeedback(http, w.Client, "hello", withToken: false);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual(0, FeedbackRows(w));
    }

    [TestMethod]
    public async Task Feedback_TheClientComesFromTheRoute_NotFromTheBody()
    {
        using var w = await WorldAsync();
        using var http = As(w.F, w.Trainer);

        var response = await FormHelper.PostFormAsync(http, "/Manage", $"/Trainer/Client/{w.Client}/Feedback",
            [new("Message", "hello"), new("ClientId", w.Stranger), new("TrainerId", w.Stranger)]);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var row = Read(w.F, db => db.Feedbacks.Single(f => f.ClientId == w.Client && f.TrainerId == w.Trainer));
        Assert.AreEqual(w.Client, row.ClientId);
        Assert.AreEqual(w.Trainer, row.TrainerId);
    }

    // ---- the placeholder is gone ----

    [TestMethod]
    public void TheComingSoonPlaceholder_IsGone_AndNothingReferencesIt()
    {
        Assert.IsFalse(File.Exists(Path.Combine(SourceScanTests.Root, "Views", "ComingSoon", "Index.cshtml")));
        Assert.IsFalse(Directory.Exists(Path.Combine(SourceScanTests.Root, "Views", "ComingSoon")));
        var offenders = Directory.EnumerateFiles(SourceScanTests.Root, "*.*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(SourceScanTests.Root, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("bin/") && !f.StartsWith("obj/") && !f.StartsWith("HealthTrack.Tests/") && !f.StartsWith("docs/")
                        && !f.StartsWith(".git/") && !f.StartsWith(".claude/") && !f.StartsWith("wwwroot/lib/")
                        && (f.EndsWith(".cs") || f.EndsWith(".cshtml")))
            .Where(f => File.ReadAllText(Path.Combine(SourceScanTests.Root, f)).Contains("ComingSoon"))
            .ToList();

        Assert.IsEmpty(offenders, "ComingSoon is still referenced in: " + string.Join(", ", offenders));
    }
}
