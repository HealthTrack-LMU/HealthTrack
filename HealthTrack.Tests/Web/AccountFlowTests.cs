using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>Stage 2: registration, login, lockout, logout and role-based redirect through the real Identity cookie flow.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AccountFlowTests
{
    private const string GenericError = "Invalid email or password.";
    private const string Pass = "Str0ng!Pass";

    private static List<KeyValuePair<string, string>> Valid(string email, params (string Key, string Value)[] overrides)
    {
        var f = new Dictionary<string, string>
        {
            ["FullName"] = "New Client",
            ["Email"] = email,
            ["Password"] = Pass,
            ["ConfirmPassword"] = Pass,
            ["DateOfBirth"] = "1995-05-05",
            ["Gender"] = "Female",
            ["HeightCm"] = "170",
            ["PrivacyConsent"] = "true"
        };
        foreach (var (k, v) in overrides)
        {
            f[k] = v;
        }

        return f.ToList();
    }

    private static Task<HttpResponseMessage> Register(HttpClient c, IEnumerable<KeyValuePair<string, string>> f) =>
        FormHelper.PostFormAsync(c, "/Account/Register", "/Account/Register", f);

    private static Task<HttpResponseMessage> Login(HttpClient c, string email, string password, string? returnUrl = null) =>
        FormHelper.PostFormAsync(c, "/Account/Login", "/Account/Login" + (returnUrl is null ? "" : "?returnUrl=" + Uri.EscapeDataString(returnUrl)),
            [new("Email", email), new("Password", password), new("RememberMe", "false")]);

    private static async Task<int> UserCount(HealthTrackFactory f, string email)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().Users.CountAsync(u => u.Email == email);
    }

    [TestMethod]
    public async Task Register_WeakPasswordAndFutureDob_ShowsBothErrors_NoUser()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await Register(client, Valid("a@test.local", ("Password", "abc"), ("ConfirmPassword", "abc"), ("DateOfBirth", "2999-01-01")));
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(html, "Password"));
        Assert.IsTrue(FormHelper.HasFieldError(html, "DateOfBirth"));
        Assert.AreEqual(0, await UserCount(factory, "a@test.local"));
    }

    [TestMethod]
    [DataRow("PrivacyConsent", "false", "PrivacyConsent")]
    [DataRow("HeightCm", "49", "HeightCm")]
    [DataRow("HeightCm", "251", "HeightCm")]
    [DataRow("FullName", "ABCDEFGHIJ0123456789ABCDEFGHIJ0123456789ABCDEFGHIJ0123456789ABCDEFGHIJ0123456789ABCDEFGHIJ0123456789X", "FullName")]
    [DataRow("ConfirmPassword", "Different1!", "ConfirmPassword")]
    public async Task Register_InvalidInput_IsRejected(string key, string value, string errorField)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await Register(client, Valid("b@test.local", (key, value)));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), errorField));
        Assert.AreEqual(0, await UserCount(factory, "b@test.local"));
    }

    [TestMethod]
    [DataRow("50", "c50@test.local")]
    [DataRow("250", "c250@test.local")]
    public async Task Register_HeightBoundaries_AreAccepted(string height, string email)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await Register(client, Valid(email, ("HeightCm", height)));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/Login", response.Headers.Location!.OriginalString);
        Assert.AreEqual(1, await UserCount(factory, email));
    }

    [TestMethod]
    public async Task Register_IgnoresPostedRole_CreatesClientOnly()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var fields = Valid("role@test.local");
        fields.Add(new("Role", AppRoles.Administrator));
        var response = await Register(client, fields);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync("role@test.local"))!;
        CollectionAssert.AreEqual(new[] { AppRoles.Client }, (await users.GetRolesAsync(user)).ToArray());
        Assert.IsTrue(user.IsActive);
        Assert.IsTrue(user.PrivacyConsentAt > DateTime.UtcNow.AddMinutes(-1));
    }

    [TestMethod]
    public async Task Register_DuplicateEmail_ShowsInlineError_NoSecondUser()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        await factory.CreateUserAsync("dup@test.local", Pass, AppRoles.Client);
        using var client = factory.CreateTestClient();

        var response = await Register(client, Valid("dup@test.local"));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "Email"));
        Assert.AreEqual(1, await UserCount(factory, "dup@test.local"));
    }

    [TestMethod]
    public async Task Register_WritesAuditRow_WithoutPassword()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();
        await Register(client, Valid("audit@test.local"));

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var id = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync("audit@test.local"))!.Id;
        var row = await context.AuditLogs.SingleAsync(a => a.Action == "Register" && a.UserId == id);
        Assert.DoesNotContain(Pass, row.Detail ?? "");
    }

    [TestMethod]
    public async Task Lockout_After5Failures_CorrectPasswordIsRefused()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        await factory.CreateUserAsync("lock@test.local", Pass, AppRoles.Client);
        using var client = factory.CreateTestClient();

        for (var i = 0; i < 5; i++)
        {
            await Login(client, "lock@test.local", "Wrong!Pass1");
        }

        var response = await Login(client, "lock@test.local", Pass);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(GenericError, await response.Content.ReadAsStringAsync());
        Assert.IsFalse(FormHelper.SetsAuthCookie(response));
    }

    [TestMethod]
    public async Task Login_AllFailures_ShowSameStatusAndMessage()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        await factory.CreateUserAsync("known@test.local", Pass, AppRoles.Client);
        await factory.CreateUserAsync("off@test.local", Pass, AppRoles.Client, isActive: false);
        await factory.CreateUserAsync("locked@test.local", Pass, AppRoles.Client);
        using var client = factory.CreateTestClient();
        for (var i = 0; i < 5; i++)
        {
            await Login(client, "locked@test.local", "Wrong!Pass1");
        }

        var attempts = new[]
        {
            await Login(client, "nobody@test.local", Pass),
            await Login(client, "known@test.local", "Wrong!Pass1"),
            await Login(client, "locked@test.local", Pass),
            await Login(client, "off@test.local", Pass)
        };

        foreach (var r in attempts)
        {
            Assert.AreEqual(HttpStatusCode.OK, r.StatusCode);
            var html = await r.Content.ReadAsStringAsync();
            Assert.Contains(GenericError, html);
            Assert.DoesNotContain("account is locked", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("attempts", html, StringComparison.OrdinalIgnoreCase);
            Assert.IsFalse(FormHelper.SetsAuthCookie(r));
        }
    }

    [TestMethod]
    public async Task Login_Success_SetsCookie_LastLoginAndAudit()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var id = await factory.CreateUserAsync("ok@test.local", Pass, AppRoles.Client);
        using var client = factory.CreateTestClient();

        var response = await Login(client, "ok@test.local", Pass);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.IsTrue(FormHelper.SetsAuthCookie(response));
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.IsNotNull((await context.Users.SingleAsync(u => u.Id == id)).LastLoginAt);
        var row = await context.AuditLogs.SingleAsync(a => a.UserId == id && a.Action == "Login");
        Assert.DoesNotContain(Pass, row.Detail ?? "");
    }

    [TestMethod]
    [DataRow(AppRoles.Client, "/Dashboard/Client")]
    [DataRow(AppRoles.Trainer, "/Dashboard/Trainer")]
    [DataRow(AppRoles.Administrator, "/Dashboard/Admin")]
    public async Task Login_RedirectsToRoleDashboard(string role, string expected)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        await factory.CreateUserAsync("r@test.local", Pass, role);
        using var client = factory.CreateTestClient();

        var response = await Login(client, "r@test.local", Pass);

        Assert.AreEqual(expected, response.Headers.Location!.OriginalString);
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync(expected)).StatusCode);
    }

    [TestMethod]
    public async Task Login_ReturnUrl_ExternalIgnored_LocalHonoured()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        await factory.CreateUserAsync("ret@test.local", Pass, AppRoles.Client);

        using var external = factory.CreateTestClient();
        var r1 = await Login(external, "ret@test.local", Pass, "https://evil.example/x");
        Assert.AreEqual("/Dashboard/Client", r1.Headers.Location!.OriginalString);

        using var local = factory.CreateTestClient();
        var r2 = await Login(local, "ret@test.local", Pass, "/Progress");
        Assert.AreEqual("/Progress", r2.Headers.Location!.OriginalString);
    }

    [TestMethod]
    [DataRow("/Account/Login")]
    [DataRow("/Account/Register")]
    [DataRow("/Account/Logout")]
    public async Task Post_WithoutAntiforgeryToken_Returns400(string url)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await client.PostAsync(url, new FormUrlEncodedContent([new KeyValuePair<string, string>("Email", "x@test.local")]));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    public async Task Logout_SignsOut_AndSignedInUsersAreRedirectedAwayFromHomeAndLogin()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        await factory.CreateUserAsync("out@test.local", Pass, AppRoles.Client);
        using var client = factory.CreateTestClient();
        await Login(client, "out@test.local", Pass);

        Assert.AreEqual("/Dashboard/Client", (await client.GetAsync("/")).Headers.Location!.OriginalString);
        Assert.AreEqual("/Dashboard/Client", (await client.GetAsync("/Account/Login")).Headers.Location!.OriginalString);
        Assert.AreEqual("/Dashboard/Client", (await client.GetAsync("/Account/Register")).Headers.Location!.OriginalString);

        var logout = await FormHelper.PostFormAsync(client, "/Dashboard/Client", "/Account/Logout", []);
        Assert.AreEqual(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.AreEqual("/Account/Login", (await client.GetAsync("/Dashboard/Client")).Headers.Location!.AbsolutePath);
    }

    [TestMethod]
    public async Task AnonymousDashboard_RedirectsToLogin_AndLoginPageRenders()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await client.GetAsync("/Dashboard/Client");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/Account/Login", response.Headers.Location!.AbsolutePath);
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync(response.Headers.Location)).StatusCode);
    }
}
