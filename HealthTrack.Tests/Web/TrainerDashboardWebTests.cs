using System.Net;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>
/// The real Trainer dashboard, the assigned-client guard on /Trainer/Client/{id} and the plan shortcuts
/// (REQ-FUNC-3.1, 3.2, 3.5, 3.6, BR-03). The page clock is fixed to 2026-11-04 12:00 UTC.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class TrainerDashboardWebTests
{
    private const string Password = "Trainer@12345";
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = DateOnly.FromDateTime(new FixedTimeProvider(Now).GetLocalNow().DateTime);

    private static HealthTrackFactory NewFactory() => new() { Clock = new FixedTimeProvider(Now) };

    private static async Task<string> NewUserAsync(HealthTrackFactory f, string name, string role, bool active = true) =>
        await f.CreateUserAsync($"{name}@test.local", Password, role, isActive: active);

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

    private static void Assign(HealthTrackFactory f, string clientId, string? trainerId) =>
        Edit(f, db => db.Users.Single(u => u.Id == clientId).TrainerId = trainerId);

    private static void Rename(HealthTrackFactory f, string userId, string fullName) =>
        Edit(f, db => db.Users.Single(u => u.Id == userId).FullName = fullName);

    private static async Task<string> PageAsync(HttpClient http, string url = "/Dashboard/Trainer")
    {
        var response = await http.GetAsync(url);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, url);
        return await response.Content.ReadAsStringAsync();
    }

    // Forbid goes through the cookie scheme: 302 to /Error/AccessDenied, which renders the 403 page.
    private static async Task<bool> IsDeniedAsync(HealthTrackFactory f, HttpClient http, string url)
    {
        var first = await http.GetAsync(url);
        if (first.StatusCode != HttpStatusCode.Redirect || first.Headers.Location!.AbsolutePath != "/Error/AccessDenied") return false;
        using var plain = f.CreateTestClient();
        return (await plain.GetAsync(first.Headers.Location)).StatusCode == HttpStatusCode.Forbidden;
    }

    private static Appointment Pending(string client, string provider, int hoursFromNow, AppointmentStatus status = AppointmentStatus.Pending) => new()
    {
        ClientId = client, ProviderId = provider, ReasonEnc = "enc-reason", Status = status,
        StartUtc = Now.UtcDateTime.AddHours(hoursFromNow), EndUtc = Now.UtcDateTime.AddHours(hoursFromNow + 1)
    };

    // ---- the table ----

    // Gherkin (Appendix C.3): 4 planned items in 7 days, 3 logged: 75 percent.
    [TestMethod]
    public async Task Dashboard_ShowsSeventyFivePercent_ForFourPlannedAndThreeLogged()
    {
        using var factory = NewFactory();
        var trainer = await NewUserAsync(factory, "t1", AppRoles.Trainer);
        var client = await NewUserAsync(factory, "c1", AppRoles.Client);
        Assign(factory, client, trainer);
        var days = new[] { Today.AddDays(-5), Today.AddDays(-2), Today.AddDays(-1), Today };
        var plan = new WorkoutPlan { TrainerId = trainer, ClientId = client, Title = "Strength", IsActive = true, StartDate = Today.AddDays(-30), EndDate = Today.AddDays(30) };
        foreach (var d in days) plan.Items.Add(new WorkoutPlanItem { DayOfWeek = d.DayOfWeek, ExerciseName = $"Move {d:MMdd}" });
        Edit(factory, db => db.Add(plan));
        Edit(factory, db => db.AddRange(days.Take(3).Select(d => new WorkoutLog
        {
            ClientId = client, ExerciseName = "Run", LogDate = d, DurationMinutes = 20, CaloriesBurned = 100,
            WorkoutPlanItemId = plan.Items.Single(i => i.DayOfWeek == d.DayOfWeek).Id
        })));
        using var http = As(factory, trainer);

        var html = await PageAsync(http);

        Assert.Contains("75%", html);
        Assert.Contains("Needs a nudge", html);
        Assert.DoesNotContain("Sample data", html);
    }

    [TestMethod]
    public async Task Dashboard_ListsOnlyAssignedClients_WithWeightBmiAndLastLog()
    {
        using var factory = NewFactory();
        var trainer = await NewUserAsync(factory, "t2", AppRoles.Trainer);
        var other = await NewUserAsync(factory, "t2o", AppRoles.Trainer);
        var mine = await NewUserAsync(factory, "c2", AppRoles.Client);
        var theirs = await NewUserAsync(factory, "c2o", AppRoles.Client);
        Rename(factory, mine, "Mine Client"); Rename(factory, theirs, "ZZ-Other-Trainers-Client");
        Assign(factory, mine, trainer); Assign(factory, theirs, other);
        Edit(factory, db => db.AddRange(
            new HealthMeasurement { ClientId = mine, MeasuredOn = Today.AddDays(-2), WeightKg = 70m, HeightCm = 175m },
            new WorkoutLog { ClientId = mine, ExerciseName = "Run", LogDate = Today.AddDays(-1), DurationMinutes = 20, CaloriesBurned = 100 },
            new HealthMeasurement { ClientId = theirs, MeasuredOn = Today, WeightKg = 143.7m, HeightCm = 175m }));
        using var http = As(factory, trainer);

        var html = await PageAsync(http);

        Assert.Contains("Mine Client", html);
        Assert.Contains("70.0 kg", html);
        Assert.Contains("BMI 22.9", html);
        Assert.Contains("Yesterday", html);
        Assert.DoesNotContain("ZZ-Other-Trainers-Client", html);
        Assert.DoesNotContain("143.7", html);
        foreach (var label in new[] { "Assigned clients", "Weight / BMI", "Adherence", "Last log", "New workout plan for", "New diet plan for",
                                      "Pending appointment requests", "Needs attention", "Adherence breakdown", "Shortcuts" })
        {
            Assert.Contains(label, html);
        }
    }

    [TestMethod]
    public async Task Dashboard_WithNothing_ShowsEveryEmptyState()
    {
        using var factory = NewFactory();
        var trainer = await NewUserAsync(factory, "t3", AppRoles.Trainer);
        using var http = As(factory, trainer);

        var html = await PageAsync(http);

        Assert.Contains("No clients are assigned to you yet.", html);
        Assert.Contains("No pending requests.", html);
        Assert.Contains("No client needs attention.", html);
        Assert.DoesNotContain("class=\"ct-row", html);
        Assert.IsTrue(Regex.IsMatch(html, @"Average adherence</span>\s*<b class=""kpi-value"">(&mdash;|&#x2014;|—)</b>"),
            "The average should be an em dash.");
        Assert.DoesNotContain("NaN", html);
    }

    [TestMethod]
    public async Task Dashboard_ClientWithNoMeasurementOrLog_ShowsDashesAndNoLogsYet()
    {
        using var factory = NewFactory();
        var trainer = await NewUserAsync(factory, "t4", AppRoles.Trainer);
        var client = await NewUserAsync(factory, "c4", AppRoles.Client);
        Assign(factory, client, trainer);
        using var http = As(factory, trainer);

        var html = await PageAsync(http);

        Assert.Contains("No logs yet", html);
        Assert.Contains("No plan", html);
        Assert.DoesNotContain("0.0 kg", html);
    }

    [TestMethod]
    public async Task Dashboard_UserTextIsEncoded()
    {
        using var factory = NewFactory();
        var trainer = await NewUserAsync(factory, "t5", AppRoles.Trainer);
        var client = await NewUserAsync(factory, "c5", AppRoles.Client);
        Rename(factory, client, "<script>alert(1)</script>");
        Assign(factory, client, trainer);
        using var http = As(factory, trainer);

        var html = await PageAsync(http);

        Assert.DoesNotContain("<script>alert(1)", html);
        Assert.Contains("&lt;script&gt;alert(1)", html);
    }

    // ---- deactivated clients (BR-09) ----

    [TestMethod]
    public async Task Dashboard_DeactivatedClient_HasABadge_NoPlanShortcuts_AndStaysReachable()
    {
        using var factory = NewFactory();
        var trainer = await NewUserAsync(factory, "t6", AppRoles.Trainer);
        var active = await NewUserAsync(factory, "c6a", AppRoles.Client);
        var gone = await NewUserAsync(factory, "c6g", AppRoles.Client, active: false);
        Assign(factory, active, trainer); Assign(factory, gone, trainer);
        using var http = As(factory, trainer);

        var html = await PageAsync(http);

        Assert.Contains("Deactivated", html);
        Assert.Contains("1 deactivated", html);
        Assert.Contains($"href=\"/WorkoutPlans/Create?clientId={active}\"", html);
        Assert.Contains($"href=\"/DietPlans/Create?clientId={active}\"", html);
        Assert.DoesNotContain($"clientId={gone}", html);
        Assert.Contains($"href=\"/Trainer/Client/{gone}\"", html);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"/Trainer/Client/{gone}")).StatusCode);
    }

    // ---- pending requests ----

    // Gherkin (REQ-FUNC-3.6): 2 Pending and 1 Approved: the count shows 2.
    [TestMethod]
    public async Task Dashboard_2PendingAnd1Approved_ShowsCountTwo_WithApproveAndRejectForms()
    {
        using var factory = NewFactory();
        var trainer = await NewUserAsync(factory, "t7", AppRoles.Trainer);
        var client = await NewUserAsync(factory, "c7", AppRoles.Client);
        Rename(factory, client, "Quinn Requester");
        Assign(factory, client, trainer);
        var a = Pending(client, trainer, 24); var b = Pending(client, trainer, 48); var c = Pending(client, trainer, 30, AppointmentStatus.Approved);
        Edit(factory, db => db.AddRange(a, b, c));
        using var http = As(factory, trainer);

        var html = await PageAsync(http);

        Assert.IsTrue(Regex.IsMatch(html, @"Pending requests</span>\s*<b class=""kpi-value"">2</b>"), "The pending count is not 2.");
        foreach (var id in new[] { a.Id, b.Id })
        {
            Assert.Contains($"action=\"/Appointments/Approve/{id}\"", html);
            Assert.Contains($"action=\"/Appointments/Reject/{id}\"", html);
        }
        Assert.DoesNotContain($"/Appointments/Approve/{c.Id}", html);
        Assert.Contains("data-confirm=\"Reject the appointment request from Quinn Requester?\"", html);
        Assert.IsGreaterThanOrEqualTo(4, Regex.Matches(html, "name=\"__RequestVerificationToken\"").Count, "Each Approve and Reject form needs a token.");
        Assert.Contains("href=\"/Appointments\"", html);
        Assert.DoesNotContain("enc-reason", html);
    }

    [TestMethod]
    public async Task Dashboard_ListShowsFive_WhileTheCountCoversAll()
    {
        using var factory = NewFactory();
        var trainer = await NewUserAsync(factory, "t8", AppRoles.Trainer);
        var client = await NewUserAsync(factory, "c8", AppRoles.Client);
        Assign(factory, client, trainer);
        Edit(factory, db => db.AddRange(Enumerable.Range(2, 7).Select(i => Pending(client, trainer, i * 30))));
        using var http = As(factory, trainer);

        var html = await PageAsync(http);

        Assert.IsTrue(Regex.IsMatch(html, @"Pending requests</span>\s*<b class=""kpi-value"">7</b>"));
        Assert.AreEqual(5, Regex.Matches(html, "action=\"/Appointments/Approve/").Count);
    }

    // ---- the assigned-client guard (BR-03) ----

    private static async Task<(HealthTrackFactory F, string Trainer, string Client, string Stranger)> GuardWorldAsync()
    {
        var f = NewFactory();
        var trainer = await NewUserAsync(f, "g-t", AppRoles.Trainer);
        var client = await NewUserAsync(f, "g-c", AppRoles.Client);
        var stranger = await NewUserAsync(f, "g-s", AppRoles.Client);
        Edit(f, db => { db.Users.Single(u => u.Id == client).TrainerId = trainer; });
        return (f, trainer, client, stranger);
    }

    [TestMethod]
    public async Task ClientPage_Assigned_Is200_AndShowsThatClientsData()
    {
        var w = await GuardWorldAsync();
        using var _ = w.F;
        Edit(w.F, db => db.AddRange(
            new HealthMeasurement { ClientId = w.Client, MeasuredOn = Today, WeightKg = 143.7m, HeightCm = 175m },
            new HealthMeasurement { ClientId = w.Stranger, MeasuredOn = Today, WeightKg = 99.9m, HeightCm = 175m }));
        using var http = As(w.F, w.Trainer);

        var response = await http.GetAsync($"/Trainer/Client/{w.Client}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("143.7", html);
        Assert.DoesNotContain("99.9", html);   // another Client's data never appears
    }

    // Gherkin (BR-03): Client C is not assigned to Trainer T: access is denied.
    [TestMethod]
    public async Task ClientPage_Unassigned_MissingOrNotAClient_AreAllTheSame403()
    {
        var w = await GuardWorldAsync();
        using var _ = w.F;
        var otherTrainer = await NewUserAsync(w.F, "g-t2", AppRoles.Trainer);
        var admin = await NewUserAsync(w.F, "g-a", AppRoles.Administrator);
        using var http = As(w.F, w.Trainer);

        foreach (var id in new[] { w.Stranger, "no-such-user", otherTrainer, admin, "%20" })
        {
            Assert.IsTrue(await IsDeniedAsync(w.F, http, $"/Trainer/Client/{id}"), $"Id {id} was not denied with the 403 page.");
        }
    }

    [TestMethod]
    public async Task ClientPage_AfterTheAdministratorReassignsTheClientAway_TheTrainerIsDeniedAtOnce()
    {
        var w = await GuardWorldAsync();
        using var _ = w.F;
        var other = await NewUserAsync(w.F, "g-t3", AppRoles.Trainer);
        var admin = await NewUserAsync(w.F, "g-a2", AppRoles.Administrator);
        using var http = As(w.F, w.Trainer);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"/Trainer/Client/{w.Client}")).StatusCode);

        using (var scope = w.F.Services.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<AdminUserService>().AssignAsync(admin, w.Client, other);
            Assert.AreEqual(AdminActionOutcome.Done, result.Outcome);
        }

        Assert.IsTrue(await IsDeniedAsync(w.F, http, $"/Trainer/Client/{w.Client}"));
    }

    [TestMethod]
    [DataRow(AppRoles.Client)]
    [DataRow(AppRoles.Administrator)]
    public async Task ClientPage_NonTrainers_AreRefused(string role)
    {
        var w = await GuardWorldAsync();
        using var _ = w.F;
        using var http = role == AppRoles.Client ? As(w.F, w.Client, role) : w.F.CreateTestClient(role);

        Assert.IsTrue(await IsDeniedAsync(w.F, http, $"/Trainer/Client/{w.Client}"));
    }

    [TestMethod]
    public async Task ClientPage_Anonymous_IsSentToLogin()
    {
        var w = await GuardWorldAsync();
        using var _ = w.F;
        using var http = w.F.CreateTestClient();

        var response = await http.GetAsync($"/Trainer/Client/{w.Client}");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    // ---- plan shortcuts: GET Create?clientId= (REQ-FUNC-3.5, BR-03) ----

    private static bool OptionSelected(string html, string id) =>
        Regex.IsMatch(html, $@"<option[^>]*\bselected\b[^>]*value=""{id}""|<option[^>]*value=""{id}""[^>]*\bselected\b");

    [TestMethod]
    [DataRow("/WorkoutPlans/Create")]
    [DataRow("/DietPlans/Create")]
    public async Task PlanCreate_ForAnAssignedActiveClient_IsOk_WithTheClientPreselected(string path)
    {
        var w = await GuardWorldAsync();
        using var _ = w.F;
        using var http = As(w.F, w.Trainer);

        var html = await PageAsync(http, $"{path}?clientId={w.Client}");

        Assert.IsTrue(OptionSelected(html, w.Client), "The client is not preselected.");
    }

    [TestMethod]
    [DataRow("/WorkoutPlans/Create")]
    [DataRow("/DietPlans/Create")]
    public async Task PlanCreate_ForUnassignedInactiveOrUnknownClients_Is403(string path)
    {
        var w = await GuardWorldAsync();
        using var _ = w.F;
        var inactive = await NewUserAsync(w.F, "g-i", AppRoles.Client, active: false);
        Assign(w.F, inactive, w.Trainer);
        using var http = As(w.F, w.Trainer);

        foreach (var id in new[] { w.Stranger, inactive, "no-such-user" })
        {
            Assert.IsTrue(await IsDeniedAsync(w.F, http, $"{path}?clientId={id}"), $"{path}?clientId={id} was not denied.");
        }
    }

    [TestMethod]
    [DataRow("/WorkoutPlans/Create")]
    [DataRow("/DietPlans/Create")]
    public async Task PlanCreate_WithoutAClientId_WorksAsBefore(string path)
    {
        var w = await GuardWorldAsync();
        using var _ = w.F;
        using var http = As(w.F, w.Trainer);

        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync(path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await http.GetAsync($"{path}?clientId=")).StatusCode);
    }

    // ---- dashboard access ----

    [TestMethod]
    [DataRow("/Dashboard/Trainer")]
    [DataRow("/Trainer/Dashboard")]
    public async Task Dashboard_BothUrls_WorkForATrainer_AndRefuseOthers(string path)
    {
        using var factory = NewFactory();
        var trainer = await NewUserAsync(factory, "a-t", AppRoles.Trainer);
        using var asTrainer = As(factory, trainer);
        using var asClient = factory.CreateTestClient(AppRoles.Client);
        using var asAdmin = factory.CreateTestClient(AppRoles.Administrator);
        using var anonymous = factory.CreateTestClient();

        Assert.AreEqual(HttpStatusCode.OK, (await asTrainer.GetAsync(path)).StatusCode);
        Assert.IsTrue(await IsDeniedAsync(factory, asClient, path));
        Assert.IsTrue(await IsDeniedAsync(factory, asAdmin, path));
        Assert.StartsWith("/Account/Login", (await anonymous.GetAsync(path)).Headers.Location!.PathAndQuery);
    }
}
