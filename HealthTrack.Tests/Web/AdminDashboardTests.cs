using System.Net;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>Admin dashboard: live aggregate KPIs, the unassigned-clients panel and the latest audit entries (REQ-FUNC-4.1, 4.2, 4.6, BR-08).</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AdminDashboardTests
{
    private const string Pass = "0ldPass!Word";

    private static Task<HttpResponseMessage> LoginAsync(HttpClient c, string email) =>
        FormHelper.PostFormAsync(c, "/Account/Login", "/Account/Login",
            [new("Email", email), new("Password", Pass), new("RememberMe", "false")]);

    private static async Task<HttpClient> SignedInAsync(HealthTrackFactory f, string email, string role)
    {
        await f.CreateUserAsync(email, Pass, role);
        var client = f.CreateTestClient();
        Assert.IsTrue(FormHelper.SetsAuthCookie(await LoginAsync(client, email)));
        return client;
    }

    private static async Task<T> WithDb<T>(HealthTrackFactory f, Func<ApplicationDbContext, Task<T>> work)
    {
        using var scope = f.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    [TestMethod]
    public async Task Admin_ShowsAggregateKpiCards_AndNoIndividualEntries()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(AppRoles.Administrator);

        var response = await client.GetAsync("/Dashboard/Admin");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        foreach (var label in new[] { "Clients", "Trainers", "Administrators", "Active users (7 days)", "Appointments by status", "Logs this week",
                                    "Workout logs", "Meal logs", "Measurement logs", "Clients without a trainer", "Recent activity" })
        {
            Assert.Contains(label, html);
        }
        Assert.DoesNotContain("<table", html, "BR-08: no individual workout or meal rows on the admin dashboard.");
        Assert.DoesNotContain("Sample data while the UI is being built", html);
    }

    // Gherkin (BR-08): counts by role are shown, but no individual workout or meal entry.
    [TestMethod]
    public async Task Admin_With5ClientsAnd2Trainers_ShowsRoleCounts_AndNoWorkoutOrMealText()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var admin = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        string firstClient = string.Empty;
        for (var i = 0; i < 5; i++) { var id = await factory.CreateUserAsync($"c{i}@test.local", Pass, AppRoles.Client); if (i == 0) firstClient = id; }
        for (var i = 0; i < 2; i++) await factory.CreateUserAsync($"t{i}@test.local", Pass, AppRoles.Trainer);
        await WithDb(factory, async db =>
        {
            db.WorkoutLogs.Add(new WorkoutLog { ClientId = firstClient, ExerciseName = "ZZ-Secret-Squats", LogDate = DateOnly.FromDateTime(DateTime.Now), DurationMinutes = 20, CaloriesBurned = 90 });
            db.MealLogs.Add(new MealLog { ClientId = firstClient, MealType = MealType.Lunch, Description = "ZZ-Secret-Pizza", LogDate = DateOnly.FromDateTime(DateTime.Now), Calories = 700 });
            await db.SaveChangesAsync();
            return 0;
        });

        var html = await (await admin.GetAsync("/Dashboard/Admin")).Content.ReadAsStringAsync();

        var (clients, trainers) = await WithDb(factory, async db => (
            await (from u in db.Users join ur in db.UserRoles on u.Id equals ur.UserId join r in db.Roles on ur.RoleId equals r.Id
                   where u.IsActive && r.Name == AppRoles.Client select u).CountAsync(),
            await (from u in db.Users join ur in db.UserRoles on u.Id equals ur.UserId join r in db.Roles on ur.RoleId equals r.Id
                   where u.IsActive && r.Name == AppRoles.Trainer select u).CountAsync()));
        Assert.IsGreaterThanOrEqualTo(5, clients);
        Assert.IsGreaterThanOrEqualTo(2, trainers);
        Assert.IsTrue(Regex.IsMatch(html, $@"Clients</span><b>{clients}</b>"), "Client count is not the real active-client count.");
        Assert.IsTrue(Regex.IsMatch(html, $@"Trainers</span><b>{trainers}</b>"), "Trainer count is not the real active-trainer count.");
        Assert.DoesNotContain("ZZ-Secret-Squats", html);
        Assert.DoesNotContain("ZZ-Secret-Pizza", html);
        Assert.DoesNotContain("<table", html);
    }

    [TestMethod]
    public async Task Admin_ShowsRealData_NotTheOldSample_AndTheDeactivatedFigure()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var admin = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        await factory.CreateUserAsync("gone@test.local", Pass, AppRoles.Client, isActive: false);

        var html = await (await admin.GetAsync("/Dashboard/Admin")).Content.ReadAsStringAsync();

        Assert.DoesNotContain("Jordan Lee", html);
        Assert.DoesNotContain("Nina Petrova", html);
        Assert.DoesNotContain("5 min ago", html);
        Assert.Contains("Deactivated", html);
        // The demo seed already holds a deactivated client, so compare with the database instead of a fixed number.
        var deactivated = await WithDb(factory, db => db.Users.CountAsync(u => !u.IsActive));
        Assert.IsGreaterThanOrEqualTo(1, deactivated);
        Assert.IsTrue(Regex.IsMatch(html, $@"Deactivated</span><b>{deactivated}</b>"), "The deactivated figure is missing or wrong.");
    }

    [TestMethod]
    public async Task Admin_UnassignedClients_ListedWithAssignLinksToTheUsersPage()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var admin = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        await factory.CreateUserAsync("free1@test.local", Pass, AppRoles.Client);

        var html = await (await admin.GetAsync("/Dashboard/Admin")).Content.ReadAsStringAsync();

        Assert.Contains("Clients without a trainer", html);
        Assert.Contains("Test Client", html);
        var links = Regex.Matches(html, @"<a[^>]*href=""(/Admin/Users#unassigned-heading)""[^>]*>Assign</a>");
        Assert.IsGreaterThanOrEqualTo(1, links.Count, "No Assign link points at /Admin/Users#unassigned-heading.");
        Assert.DoesNotContain("href=\"#\"", html);
    }

    [TestMethod]
    public async Task Admin_HasQuickLinksToTheUserListAndReports()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(AppRoles.Administrator);

        var html = await (await client.GetAsync("/Dashboard/Admin")).Content.ReadAsStringAsync();

        Assert.Contains("href=\"/Admin/Users\"", html);
        Assert.Contains("href=\"/Reports\"", html);
    }

    // Gherkin (REQ-FUNC-4.6): a login writes an AuditLogs row and it shows in the activity panel.
    [TestMethod]
    public async Task Login_WritesAnAuditRow_AndItAppearsInRecentActivity()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var clientId = await factory.CreateUserAsync("who@test.local", Pass, AppRoles.Client);
        using (var visitor = factory.CreateTestClient())
        {
            Assert.IsTrue(FormHelper.SetsAuthCookie(await LoginAsync(visitor, "who@test.local")));
        }

        var row = await WithDb(factory, db => db.AuditLogs.AsNoTracking().SingleAsync(a => a.UserId == clientId && a.Action == "Login"));
        Assert.IsTrue(row.CreatedAt > DateTime.UtcNow.AddMinutes(-5));

        using var admin = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var html = await (await admin.GetAsync("/Dashboard/Admin")).Content.ReadAsStringAsync();

        Assert.Contains("Test Client", html);
        Assert.Contains("Signed in", html);
    }

    [TestMethod]
    public async Task Activity_ShowsAnonymousForUnknownAccounts_AndNeverTheTypedEmailOrDetail()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using (var visitor = factory.CreateTestClient())
        {
            await FormHelper.PostFormAsync(visitor, "/Account/Login", "/Account/Login",
                [new("Email", "typed-secret@nowhere.test"), new("Password", "x"), new("RememberMe", "false")]);
        }

        using var admin = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var html = await (await admin.GetAsync("/Dashboard/Admin")).Content.ReadAsStringAsync();

        Assert.Contains("Anonymous", html);
        Assert.DoesNotContain("typed-secret@nowhere.test", html);
        Assert.DoesNotContain("Unknown account", html);
    }

    [TestMethod]
    public async Task Activity_HtmlInANameIsEncoded()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var id = await factory.CreateUserAsync("xss@test.local", Pass, AppRoles.Client);
        await WithDb(factory, async db =>
        {
            (await db.Users.SingleAsync(u => u.Id == id)).FullName = "<script>alert(1)</script>";
            db.AuditLogs.Add(new AuditLog { UserId = id, Action = "Login", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            return 0;
        });
        using var admin = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);

        var html = await (await admin.GetAsync("/Dashboard/Admin")).Content.ReadAsStringAsync();

        Assert.DoesNotContain("<script>alert(1)", html);
        Assert.Contains("&lt;script&gt;alert(1)", html);
    }

    [TestMethod]
    public async Task Activity_UnknownActionFallsBackToTheRawName_AndEmptyStateIsShownWhenNone()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var admin = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        await WithDb(factory, async db =>
        {
            db.AuditLogs.Add(new AuditLog { UserId = null, Action = "BrandNewAction", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            return 0;
        });

        var html = await (await admin.GetAsync("/Dashboard/Admin")).Content.ReadAsStringAsync();
        Assert.Contains("BrandNewAction", html);

        await WithDb(factory, async db => await db.AuditLogs.ExecuteDeleteAsync());
        var empty = await (await admin.GetAsync("/Dashboard/Admin")).Content.ReadAsStringAsync();
        Assert.Contains("No activity recorded yet.", empty);
    }

    [TestMethod]
    [DataRow(AppRoles.Client)]
    [DataRow(AppRoles.Trainer)]
    public async Task Admin_NonAdministrator_IsSentToAccessDenied(string role)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = await SignedInAsync(factory, $"{role}@test.local", role);

        var response = await client.GetAsync("/Dashboard/Admin");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Error/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [TestMethod]
    public async Task Admin_Anonymous_RedirectsToLogin()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await client.GetAsync("/Dashboard/Admin");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/Login", response.Headers.Location!.PathAndQuery);
    }
}
