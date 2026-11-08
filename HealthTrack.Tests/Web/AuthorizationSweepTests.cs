using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>Stage 4: role x endpoint matrix, fail-closed fallback policy, BR-09 session rejection and request-supplied ids (REQ-FUNC-1.6, REQ-NF-SEC-3.5).</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AuthorizationSweepTests
{
    private const string Anonymous = "Anonymous";
    private const string Ok = "200";
    private const string Login = "login";
    private const string Denied = "denied";

    // path, then expected result for Anonymous, Client, Trainer, Administrator.
    [TestMethod]
    [DataRow("/Dashboard/Client", Login, Ok, Denied, Denied)]
    [DataRow("/Dashboard/Trainer", Login, Denied, Ok, Denied)]
    [DataRow("/Dashboard/Admin", Login, Denied, Denied, Ok)]
    [DataRow("/Manage", Login, Ok, Ok, Ok)]
    [DataRow("/Trainer/Client/no-such-user/WeightData", Login, Denied, Denied, Denied)]   // a Trainer with no such assigned Client is denied too
    [DataRow("/Trainer/Client/no-such-user", Login, Denied, Denied, Denied)]
    [DataRow("/Admin/Users/Create", Login, Denied, Denied, Ok)]
    [DataRow("/Admin/Users", Login, Denied, Denied, Ok)]
    [DataRow("/__test/protected", Login, Ok, Ok, Ok)]
    [DataRow("/__test/admin-only", Login, Denied, Denied, Ok)]
    public async Task RoleMatrix_EveryExistingEndpoint(string path, string anonymous, string client, string trainer, string admin)
    {
        using var factory = new HealthTrackFactory();
        var expected = new Dictionary<string, string>
        {
            [Anonymous] = anonymous, [AppRoles.Client] = client, [AppRoles.Trainer] = trainer, [AppRoles.Administrator] = admin
        };

        foreach (var (role, result) in expected)
        {
            using var http = factory.CreateTestClient(role == Anonymous ? null : role);
            var response = await http.GetAsync(path);

            switch (result)
            {
                case Ok:
                    Assert.AreEqual(System.Net.HttpStatusCode.OK, response.StatusCode, $"{role} on {path}");
                    break;
                case Login:
                    Assert.AreEqual(System.Net.HttpStatusCode.Redirect, response.StatusCode, $"{role} on {path}");
                    Assert.AreEqual("/Account/Login", response.Headers.Location!.AbsolutePath, $"{role} on {path}");
                    break;
                default:
                    Assert.AreEqual(System.Net.HttpStatusCode.Redirect, response.StatusCode, $"{role} on {path}");
                    Assert.AreEqual("/Error/AccessDenied", response.Headers.Location!.AbsolutePath, $"{role} on {path}");
                    Assert.AreEqual(System.Net.HttpStatusCode.Forbidden, (await http.GetAsync(response.Headers.Location)).StatusCode, $"{role} on {path}");
                    break;
            }
        }
    }

    // Gherkin (SRS 3.1): the Access Denied page, and none of the other dashboard's content. Route is /Dashboard/Trainer (SRS 4.1).
    [TestMethod]
    [DataRow(AppRoles.Client, "/Dashboard/Trainer", "Your assigned clients and pending requests will appear here.")]
    [DataRow(AppRoles.Trainer, "/Dashboard/Admin", "System counts, assignments and recent activity will appear here.")]
    public async Task WrongDashboard_ShowsAccessDenied_AndNoOtherDashboardContent(string role, string path, string marker)
    {
        using var factory = new HealthTrackFactory();
        using var http = factory.CreateTestClient(role);

        var first = await http.GetAsync(path);
        Assert.DoesNotContain(marker, await first.Content.ReadAsStringAsync());

        var page = await http.GetAsync(first.Headers.Location);
        var html = await page.Content.ReadAsStringAsync();
        Assert.AreEqual(System.Net.HttpStatusCode.Forbidden, page.StatusCode);
        Assert.DoesNotContain(marker, html, "The denied page must not carry the other role's dashboard content.");
        Assert.IsTrue(html.Contains("Access", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    [DataRow("/")]
    [DataRow("/Home/Privacy")]
    [DataRow("/Account/Login")]
    [DataRow("/Account/Register")]
    [DataRow("/css/site.css")]
    [DataRow("/lib/bootstrap/dist/css/bootstrap.min.css")]
    public async Task PublicPages_AreOpenToAnonymous_WithFallbackPolicyOn(string path)
    {
        using var factory = new HealthTrackFactory();
        using var http = factory.CreateTestClient();

        Assert.AreEqual(System.Net.HttpStatusCode.OK, (await http.GetAsync(path)).StatusCode, path);
    }

    [TestMethod]
    public async Task ErrorPages_AreOpenToAnonymous()
    {
        using var factory = new HealthTrackFactory();
        using var http = factory.CreateTestClient();

        Assert.AreEqual(System.Net.HttpStatusCode.Forbidden, (await http.GetAsync("/Error/AccessDenied")).StatusCode);
        var missing = await http.GetAsync("/does-not-exist");
        Assert.AreEqual(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
    }

    [TestMethod]
    public async Task FallbackPolicy_ProtectsAnEndpointWithoutAttributes()
    {
        using var factory = new HealthTrackFactory();

        using var anonymous = factory.CreateTestClient();
        var response = await anonymous.GetAsync("/__test/unmarked");
        Assert.AreEqual(System.Net.HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/Account/Login", response.Headers.Location!.AbsolutePath);

        using var signedIn = factory.CreateTestClient(AppRoles.Client);
        Assert.AreEqual(System.Net.HttpStatusCode.OK, (await signedIn.GetAsync("/__test/unmarked")).StatusCode);
    }

    // BR-09: an existing session dies on the next request once the account is deactivated.
    [TestMethod]
    public async Task DeactivatedUser_IsRejectedOnNextRequest_AndCookieStopsWorking()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var id = await factory.CreateUserAsync("gone@test.local", "Str0ng!Pass", AppRoles.Client);

        using var http = factory.CreateTestClient();
        var login = await FormHelper.PostFormAsync(http, "/Account/Login", "/Account/Login",
            [new("Email", "gone@test.local"), new("Password", "Str0ng!Pass"), new("RememberMe", "false")]);
        Assert.IsTrue(FormHelper.SetsAuthCookie(login));
        var cookie = login.Headers.GetValues("Set-Cookie").First(v => v.StartsWith(".AspNetCore.Identity.Application=")).Split(';')[0];

        Assert.AreEqual(System.Net.HttpStatusCode.OK, (await http.GetAsync("/Manage")).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
        }

        var rejected = await http.GetAsync("/Manage");
        Assert.AreEqual(System.Net.HttpStatusCode.Redirect, rejected.StatusCode);
        Assert.AreEqual("/Account/Login", rejected.Headers.Location!.AbsolutePath);

        // The old cookie value, replayed by a fresh client, no longer works.
        using var replay = factory.CreateTestClient();
        replay.DefaultRequestHeaders.Add("Cookie", cookie);
        var replayed = await replay.GetAsync("/Manage");
        Assert.AreEqual(System.Net.HttpStatusCode.Redirect, replayed.StatusCode);
        Assert.AreEqual("/Account/Login", replayed.Headers.Location!.AbsolutePath);
    }

    // A user id from the query string or form body never overrides the signed-in user.
    [TestMethod]
    public async Task RequestSuppliedClientId_NeverOverridesCurrentUser()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var clientA = await factory.CreateUserAsync("a@test.local", "Str0ng!Pass", AppRoles.Client);
        var clientB = await factory.CreateUserAsync("b@test.local", "Str0ng!Pass", AppRoles.Client);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.WorkoutLogs.Add(new WorkoutLog { ClientId = clientA, ExerciseName = "Run", LogDate = new DateOnly(2026, 1, 1), DurationMinutes = 30, CaloriesBurned = 200 });
            db.WorkoutLogs.AddRange(Enumerable.Range(0, 3).Select(i => new WorkoutLog { ClientId = clientB, ExerciseName = "Row", LogDate = new DateOnly(2026, 1, 2), DurationMinutes = 20, CaloriesBurned = 100 }));
            await db.SaveChangesAsync();
        }

        using var http = factory.CreateTestClient();
        await FormHelper.PostFormAsync(http, "/Account/Login", "/Account/Login",
            [new("Email", "a@test.local"), new("Password", "Str0ng!Pass"), new("RememberMe", "false")]);

        // Query string: still only A's single row.
        Assert.AreEqual("1", await (await http.GetAsync($"/__test/scope/my-logs?clientId={clientB}")).Content.ReadAsStringAsync());

        // Posts now need the global anti-forgery token; a signed-in page supplies one.
        var token = await FormHelper.GetTokenAsync(http, "/Manage");

        // Form body: asking for B's data is refused.
        var refused = await http.PostAsync("/__test/scope/client-logs", new FormUrlEncodedContent([new("clientId", clientB), new("__RequestVerificationToken", token)]));
        Assert.AreEqual("/Error/AccessDenied", refused.Headers.Location!.AbsolutePath);

        // Own id is fine.
        var own = await http.PostAsync("/__test/scope/client-logs", new FormUrlEncodedContent([new("clientId", clientA), new("__RequestVerificationToken", token)]));
        Assert.AreEqual("1", await own.Content.ReadAsStringAsync());
    }

    [TestMethod]
    public async Task MissingAndForbiddenRecords_GiveTheSameResponse()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var clientA = await factory.CreateUserAsync("a2@test.local", "Str0ng!Pass", AppRoles.Client);
        var clientB = await factory.CreateUserAsync("b2@test.local", "Str0ng!Pass", AppRoles.Client);
        int otherId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var log = new WorkoutLog { ClientId = clientB, ExerciseName = "Row", LogDate = new DateOnly(2026, 1, 2), DurationMinutes = 20, CaloriesBurned = 100 };
            db.WorkoutLogs.Add(log);
            await db.SaveChangesAsync();
            otherId = log.Id;
        }

        using var http = factory.CreateTestClient();
        await FormHelper.PostFormAsync(http, "/Account/Login", "/Account/Login",
            [new("Email", "a2@test.local"), new("Password", "Str0ng!Pass"), new("RememberMe", "false")]);

        var forbidden = await http.GetAsync($"/__test/scope/log/{otherId}");
        var missing = await http.GetAsync("/__test/scope/log/999999");

        Assert.AreEqual(forbidden.StatusCode, missing.StatusCode);
        // Only the echoed ReturnUrl differs, which is the caller's own request path.
        Assert.AreEqual(forbidden.Headers.Location!.AbsolutePath, missing.Headers.Location!.AbsolutePath);
        Assert.AreEqual("/Error/AccessDenied", missing.Headers.Location!.AbsolutePath);
    }
}
