using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Web;

/// <summary>
/// Stage P1, real cookie flow: the Administrator user list, deactivate and reactivate, and trainer assignment
/// (REQ-FUNC-4.2 to 4.5, BR-08, BR-09).
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class AdminUsersWebTests
{
    private const string Pass = "0ldPass!Word";
    private const string GenericError = "Invalid email or password.";

    private static Task<HttpResponseMessage> LoginAsync(HttpClient c, string email, string password) =>
        FormHelper.PostFormAsync(c, "/Account/Login", "/Account/Login",
            [new("Email", email), new("Password", password), new("RememberMe", "false")]);

    private static async Task<(HttpClient Client, string Id)> SignedInAsync(HealthTrackFactory f, string email, string role)
    {
        var id = await f.CreateUserAsync(email, Pass, role);
        var client = f.CreateTestClient();
        Assert.IsTrue(FormHelper.SetsAuthCookie(await LoginAsync(client, email, Pass)));
        return (client, id);
    }

    private static Task<HttpResponseMessage> Post(HttpClient c, string url, params (string Key, string Value)[] fields) =>
        FormHelper.PostFormAsync(c, "/Admin/Users", url, fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));

    private static async Task<List<AuditLog>> AuditRows(HealthTrackFactory f)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AuditLogs.AsNoTracking().ToListAsync();
    }

    private static async Task<ApplicationUser> UserOf(HealthTrackFactory f, string id)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == id);
    }

    // ---- Gherkin: deactivated users cannot log in; nothing is deleted ----

    [TestMethod]
    public async Task DeactivatedClient_LoginIsRefused_WithTheSameResponseAsAnUnknownEmail()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var clientId = await factory.CreateUserAsync("clienta@test.local", Pass, AppRoles.Client);

        var deactivate = await Post(admin, $"/Admin/Users/{clientId}/Deactivate");
        Assert.AreEqual(HttpStatusCode.Redirect, deactivate.StatusCode);

        using var visitor1 = factory.CreateTestClient();
        using var visitor2 = factory.CreateTestClient();
        var deactivated = await LoginAsync(visitor1, "clienta@test.local", Pass);
        var unknown = await LoginAsync(visitor2, "nobody@test.local", Pass);

        Assert.AreEqual(unknown.StatusCode, deactivated.StatusCode);
        Assert.IsFalse(FormHelper.SetsAuthCookie(deactivated));
        Assert.Contains(GenericError, await deactivated.Content.ReadAsStringAsync());
        Assert.Contains(GenericError, await unknown.Content.ReadAsStringAsync());
        Assert.IsFalse((await UserOf(factory, clientId)).IsActive);
    }

    [TestMethod]
    public async Task SignedInUser_DeactivatedByTheAdministrator_IsRejectedOnTheNextRequest()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var (client, clientId) = await SignedInAsync(factory, "clientb@test.local", AppRoles.Client);
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync("/Manage")).StatusCode);

        await Post(admin, $"/Admin/Users/{clientId}/Deactivate");
        var next = await client.GetAsync("/Manage");

        Assert.AreEqual(HttpStatusCode.Redirect, next.StatusCode);
        Assert.StartsWith("/Account/Login", next.Headers.Location!.PathAndQuery);
    }

    [TestMethod]
    public async Task ReactivatedUser_CanLogInAgain()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var clientId = await factory.CreateUserAsync("clientc@test.local", Pass, AppRoles.Client);
        await Post(admin, $"/Admin/Users/{clientId}/Deactivate");

        var reactivate = await Post(admin, $"/Admin/Users/{clientId}/Reactivate");

        Assert.AreEqual(HttpStatusCode.Redirect, reactivate.StatusCode);
        using var visitor = factory.CreateTestClient();
        Assert.IsTrue(FormHelper.SetsAuthCookie(await LoginAsync(visitor, "clientc@test.local", Pass)));
        Assert.IsTrue((await UserOf(factory, clientId)).IsActive);
    }

    // ---- access control ----

    [TestMethod]
    [DataRow("/Admin/Users")]
    public async Task List_Anonymous_RedirectsToLogin(string url)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await client.GetAsync(url);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    [TestMethod]
    [DataRow(AppRoles.Client)]
    [DataRow(AppRoles.Trainer)]
    public async Task ListAndActions_NonAdministrator_AreSentToAccessDenied_AndChangeNothing(string role)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (caller, _) = await SignedInAsync(factory, $"{role}@test.local", role);
        var victim = await factory.CreateUserAsync("victim@test.local", Pass, AppRoles.Client);
        var trainer = await factory.CreateUserAsync("coach@test.local", Pass, AppRoles.Trainer);

        var list = await caller.GetAsync("/Admin/Users");
        // A non-admin cannot open /Admin/Users, so the token comes from /Manage (open to every signed-in user).
        var deactivate = await FormHelper.PostFormAsync(caller, "/Manage", $"/Admin/Users/{victim}/Deactivate", []);
        var assign = await FormHelper.PostFormAsync(caller, "/Manage", $"/Admin/Users/{victim}/Assign", [new("trainerId", trainer)]);

        foreach (var response in new[] { list, deactivate, assign })
        {
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/Error/AccessDenied", response.Headers.Location!.PathAndQuery);
        }

        var after = await UserOf(factory, victim);
        Assert.IsTrue(after.IsActive);
        Assert.IsNull(after.TrainerId);
    }

    [TestMethod]
    public async Task Post_WithoutAntiforgeryToken_IsRejected()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var clientId = await factory.CreateUserAsync("clientd@test.local", Pass, AppRoles.Client);

        var response = await FormHelper.PostFormAsync(admin, "/Admin/Users", $"/Admin/Users/{clientId}/Deactivate", [], withToken: false);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.IsTrue((await UserOf(factory, clientId)).IsActive);
    }

    // ---- deactivate / reactivate behaviour ----

    [TestMethod]
    public async Task Deactivate_UnknownId_ShowsThe404Page()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);

        var deactivate = await Post(admin, "/Admin/Users/no-such-id/Deactivate");
        var reactivate = await Post(admin, "/Admin/Users/no-such-id/Reactivate");

        Assert.AreEqual(HttpStatusCode.NotFound, deactivate.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, reactivate.StatusCode);
    }

    [TestMethod]
    public async Task Deactivate_OwnAccount_ShowsAFriendlyMessage_AndStaysActive()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, adminId) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);

        var response = await Post(admin, $"/Admin/Users/{adminId}/Deactivate");
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var page = await (await admin.GetAsync(response.Headers.Location)).Content.ReadAsStringAsync();

        Assert.Contains("own account", page);
        Assert.IsTrue((await UserOf(factory, adminId)).IsActive);
    }

    [TestMethod]
    public async Task Deactivate_RepeatedAction_IsAFriendlyNoOp()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var clientId = await factory.CreateUserAsync("cliente@test.local", Pass, AppRoles.Client);
        await Post(admin, $"/Admin/Users/{clientId}/Deactivate");

        var again = await Post(admin, $"/Admin/Users/{clientId}/Deactivate");

        Assert.AreEqual(HttpStatusCode.Redirect, again.StatusCode);
        Assert.HasCount(1, (await AuditRows(factory)).Where(a => a.Action == "AdminDeactivateUser" && a.Detail == clientId).ToList());
    }

    [TestMethod]
    public async Task Redirect_KeepsTheFilters()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var clientId = await factory.CreateUserAsync("clientf@test.local", Pass, AppRoles.Client);

        var response = await Post(admin, $"/Admin/Users/{clientId}/Deactivate",
            ("Search", "test"), ("RoleFilter", "Client"), ("StatusFilter", "Active"), ("Page", "2"));

        var location = response.Headers.Location!.OriginalString;
        Assert.StartsWith("/Admin/Users", location);
        Assert.Contains("search=test", location);
        Assert.Contains("role=Client", location);
        Assert.Contains("status=Active", location);
        Assert.Contains("page=2", location);
    }

    // ---- the list page ----

    [TestMethod]
    public async Task List_ShowsAccountDetails_ButNeverWorkoutMealOrMeasurementData()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var clientId = await factory.CreateUserAsync("clientg@test.local", Pass, AppRoles.Client);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var workout = ValidWorkoutLog(); workout.ClientId = clientId; workout.ExerciseName = "ZZ-Secret-Squats";
            var meal = ValidMealLog(); meal.ClientId = clientId; meal.Description = "ZZ-Secret-Pizza";
            db.AddRange(workout, meal);
            await db.SaveChangesAsync();
        }

        var response = await admin.GetAsync("/Admin/Users?search=clientg");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("clientg@test.local", html);
        Assert.Contains("pill-success", html);
        Assert.Contains("/Admin/Users/Create", html);
        Assert.DoesNotContain("ZZ-Secret-Squats", html);
        Assert.DoesNotContain("ZZ-Secret-Pizza", html);
    }

    [TestMethod]
    public async Task List_InvalidQueryValues_DoNotThrow()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);

        foreach (var query in new[] { "?page=abc", "?page=-3", "?page=99999999999999", "?role=Hacker&status=zzz", "?search=%27%3B--" })
        {
            Assert.AreEqual(HttpStatusCode.OK, (await admin.GetAsync("/Admin/Users" + query)).StatusCode, query);
        }
    }

    // BR-09 wording: users are deactivated, never "inactive", in the filter, the badge and the buttons.
    [TestMethod]
    public async Task List_UsesTheWordDeactivated_NeverInactive()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var goneId = await factory.CreateUserAsync("gone-word@test.local", Pass, AppRoles.Client, isActive: false);

        var all = await (await admin.GetAsync("/Admin/Users?search=gone-word")).Content.ReadAsStringAsync();
        var filtered = await (await admin.GetAsync("/Admin/Users?status=Deactivated&search=gone-word")).Content.ReadAsStringAsync();

        foreach (var html in new[] { all, filtered })
        {
            Assert.DoesNotContain("Inactive", html, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("<option value=\"Deactivated\" selected", filtered);
        Assert.Contains("gone-word@test.local", filtered);
        Assert.Contains($"/Admin/Users/{goneId}/Reactivate", filtered);
    }

    [TestMethod]
    public async Task List_NoMatch_ShowsAnEmptyStateMessage()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);

        var html = await (await admin.GetAsync("/Admin/Users?search=zzz-nobody-has-this-name")).Content.ReadAsStringAsync();

        Assert.Contains("No users match", html);
    }

    [TestMethod]
    public async Task List_PagerLinksKeepTheFilters()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        for (var i = 0; i < 12; i++) await factory.CreateUserAsync($"pager{i}@test.local", Pass, AppRoles.Client);

        var html = await (await admin.GetAsync("/Admin/Users?role=Client&search=test&status=Active")).Content.ReadAsStringAsync();

        Assert.Contains("Page 1 of", html);
        var next = System.Text.RegularExpressions.Regex.Match(html, "<a[^>]*href=\"([^\"]*page=2[^\"]*)\"");
        Assert.IsTrue(next.Success, "No link to page 2.");
        var href = WebUtility.HtmlDecode(next.Groups[1].Value);
        Assert.Contains("role=Client", href);
        Assert.Contains("search=test", href);
        Assert.Contains("status=Active", href);
    }

    // ---- assignment end to end ----

    [TestMethod]
    public async Task Assign_FromTheForm_SetsTheTrainer_AndTheClientSeesTheAlertOnTheNextPage()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var (client, clientId) = await SignedInAsync(factory, "clienth@test.local", AppRoles.Client);
        var trainerId = await factory.CreateUserAsync("coach2@test.local", Pass, AppRoles.Trainer);

        var response = await Post(admin, $"/Admin/Users/{clientId}/Assign", ("trainerId", trainerId));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual(trainerId, (await UserOf(factory, clientId)).TrainerId);
        var notifications = await (await client.GetAsync("/Notifications")).Content.ReadAsStringAsync();
        Assert.IsTrue(notifications.Contains("trainer", StringComparison.OrdinalIgnoreCase), "The client's Notifications page shows no assignment alert.");
        Assert.HasCount(1, (await AuditRows(factory)).Where(a => a.Action == "AdminAssignTrainer" && a.Detail!.StartsWith($"Client {clientId},")).ToList());
    }

    [TestMethod]
    public async Task Assign_WithAMissingTrainer_ChangesNothing()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var clientId = await factory.CreateUserAsync("clienti@test.local", Pass, AppRoles.Client);

        var response = await Post(admin, $"/Admin/Users/{clientId}/Assign");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.IsNull((await UserOf(factory, clientId)).TrainerId);
    }

    [TestMethod]
    public async Task Unassign_FromTheForm_ClearsTheTrainer()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var clientId = await factory.CreateUserAsync("clientj@test.local", Pass, AppRoles.Client);
        var trainerId = await factory.CreateUserAsync("coach3@test.local", Pass, AppRoles.Trainer);
        await Post(admin, $"/Admin/Users/{clientId}/Assign", ("trainerId", trainerId));

        var response = await Post(admin, $"/Admin/Users/{clientId}/Unassign");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.IsNull((await UserOf(factory, clientId)).TrainerId);
    }

    [TestMethod]
    public async Task Assign_UnknownClient_ShowsThe404Page()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var (admin, _) = await SignedInAsync(factory, "boss@test.local", AppRoles.Administrator);
        var trainerId = await factory.CreateUserAsync("coach4@test.local", Pass, AppRoles.Trainer);

        var response = await Post(admin, "/Admin/Users/no-such-id/Assign", ("trainerId", trainerId));

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }
}
