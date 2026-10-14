using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HealthTrack.Tests.Web;

/// <summary>Audit fixes: Gherkin alias route, global anti-forgery, uniform login failures, trimmed emails.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AuditFixTests
{
    private const string TrainerMarker = "Your assigned clients and pending requests will appear here.";
    private const string Pass = "Str0ng!Pass";
    private const string GenericError = "Invalid email or password.";

    // ---- Fix 1: /Trainer/Dashboard (SRS 3.1 Gherkin) ----

    [TestMethod]
    public async Task TrainerDashboardAlias_ClientGetsAccessDenied_WithNoTrainerContent()
    {
        using var factory = new HealthTrackFactory();
        using var http = factory.CreateTestClient(AppRoles.Client);

        var first = await http.GetAsync("/Trainer/Dashboard");
        Assert.AreEqual(System.Net.HttpStatusCode.Redirect, first.StatusCode);
        Assert.AreEqual("/Error/AccessDenied", first.Headers.Location!.AbsolutePath);
        Assert.DoesNotContain(TrainerMarker, await first.Content.ReadAsStringAsync());

        var page = await http.GetAsync(first.Headers.Location);
        Assert.AreEqual(System.Net.HttpStatusCode.Forbidden, page.StatusCode);
        Assert.DoesNotContain(TrainerMarker, await page.Content.ReadAsStringAsync());
    }

    [TestMethod]
    [DataRow("/Dashboard/Trainer")]
    [DataRow("/Trainer/Dashboard")]
    public async Task TrainerDashboard_BothUrls_TrainerOk_AnonymousLogin_AdminDenied(string path)
    {
        using var factory = new HealthTrackFactory();

        using var trainer = factory.CreateTestClient(AppRoles.Trainer);
        var ok = await trainer.GetAsync(path);
        Assert.AreEqual(System.Net.HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains(TrainerMarker, await ok.Content.ReadAsStringAsync());

        using var anonymous = factory.CreateTestClient();
        Assert.AreEqual("/Account/Login", (await anonymous.GetAsync(path)).Headers.Location!.AbsolutePath);

        using var admin = factory.CreateTestClient(AppRoles.Administrator);
        var denied = await admin.GetAsync(path);
        Assert.AreEqual("/Error/AccessDenied", denied.Headers.Location!.AbsolutePath);
        Assert.AreEqual(System.Net.HttpStatusCode.Forbidden, (await admin.GetAsync(denied.Headers.Location)).StatusCode);
    }

    [TestMethod]
    [DataRow("/Client/Dashboard")]
    [DataRow("/Admin/Dashboard")]
    public async Task OtherDashboards_HaveNoAlias(string path)
    {
        using var factory = new HealthTrackFactory();
        using var http = factory.CreateTestClient(AppRoles.Administrator);

        Assert.AreEqual(System.Net.HttpStatusCode.NotFound, (await http.GetAsync(path)).StatusCode);
    }

    // ---- Fix 2: global anti-forgery ----

    [TestMethod]
    public void GlobalAntiforgeryFilter_IsRegistered()
    {
        using var factory = new HealthTrackFactory();
        var options = factory.Services.GetRequiredService<IOptions<MvcOptions>>().Value;

        Assert.IsTrue(options.Filters.OfType<AutoValidateAntiforgeryTokenAttribute>().Any());
    }

    [TestMethod]
    public async Task PostWithoutAttribute_NeedsToken_400WithoutAndOkWith()
    {
        using var factory = new HealthTrackFactory();
        using var http = factory.CreateTestClient();

        var without = await http.PostAsync("/__test/post-no-token-attribute", new FormUrlEncodedContent([]));
        Assert.AreEqual(System.Net.HttpStatusCode.BadRequest, without.StatusCode);

        var token = await FormHelper.GetTokenAsync(http, "/Account/Login");
        var with = await http.PostAsync("/__test/post-no-token-attribute", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]));
        Assert.AreEqual(System.Net.HttpStatusCode.OK, with.StatusCode);
    }

    // ---- Fix 3: uniform login failure ----

    [TestMethod]
    public async Task Login_UnknownWrongPasswordAndDeactivated_ReturnSameStatusAndText()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        await factory.CreateUserAsync("real@test.local", Pass, AppRoles.Client);
        await factory.CreateUserAsync("off@test.local", Pass, AppRoles.Client, isActive: false);

        async Task<(System.Net.HttpStatusCode, bool)> Attempt(string email, string password)
        {
            using var http = factory.CreateTestClient();
            var r = await FormHelper.PostFormAsync(http, "/Account/Login", "/Account/Login",
                [new("Email", email), new("Password", password), new("RememberMe", "false")]);
            return (r.StatusCode, (await r.Content.ReadAsStringAsync()).Contains(GenericError));
        }

        var unknown = await Attempt("nobody@test.local", Pass);
        var wrong = await Attempt("real@test.local", "Wr0ng!Pass");
        var deactivated = await Attempt("off@test.local", Pass);

        Assert.AreEqual(System.Net.HttpStatusCode.OK, unknown.Item1);
        Assert.IsTrue(unknown.Item2);
        Assert.AreEqual(unknown, wrong);
        Assert.AreEqual(unknown, deactivated);
    }

    // ---- Fix 4: trimmed email ----

    [TestMethod]
    public async Task Login_EmailWithTrailingSpace_Succeeds()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        await factory.CreateUserAsync("trim@test.local", Pass, AppRoles.Client);
        using var http = factory.CreateTestClient();

        var r = await FormHelper.PostFormAsync(http, "/Account/Login", "/Account/Login",
            [new("Email", "trim@test.local "), new("Password", Pass), new("RememberMe", "false")]);

        Assert.AreEqual(System.Net.HttpStatusCode.Redirect, r.StatusCode);
        Assert.IsTrue(FormHelper.SetsAuthCookie(r));
    }

    [TestMethod]
    public async Task Register_EmailWithSurroundingSpaces_StoresTrimmedOrRejectsInline_Never500()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var http = factory.CreateTestClient();

        var r = await FormHelper.PostFormAsync(http, "/Account/Register", "/Account/Register",
        [
            new("FullName", "Spacey"), new("Email", "  space@test.local  "), new("Password", Pass), new("ConfirmPassword", Pass),
            new("DateOfBirth", "1995-05-05"), new("Gender", "Female"), new("HeightCm", "170"), new("PrivacyConsent", "true")
        ]);

        Assert.IsLessThan(500, (int)r.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (r.StatusCode == System.Net.HttpStatusCode.Redirect)
        {
            var user = await db.Users.SingleAsync(u => u.Email == "space@test.local");
            Assert.AreEqual("space@test.local", user.UserName);
        }
        else
        {
            Assert.IsTrue(FormHelper.HasFieldError(await r.Content.ReadAsStringAsync(), "Email"));
            Assert.IsFalse(await db.Users.AnyAsync(u => u.Email!.Contains("space@test.local")));
        }
    }
}
