using System.Net;
using HealthTrack.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>Stage 4: tokens, over-posting, server-side validation, consent and the medical notice through the real pipeline.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class Stage4WebTests
{
    private const string Pass = "Str0ng!Pass";
    private static readonly DateTimeOffset Moment = new(2026, 5, 6, 7, 8, 9, TimeSpan.Zero);

    private static List<KeyValuePair<string, string>> Valid(string email, params (string Key, string Value)[] extra)
    {
        var f = new List<KeyValuePair<string, string>>
        {
            new("FullName", "New Client"), new("Email", email), new("Password", Pass), new("ConfirmPassword", Pass),
            new("DateOfBirth", "1995-05-05"), new("Gender", "Female"), new("HeightCm", "170"), new("PrivacyConsent", "true")
        };
        f.AddRange(extra.Select(e => new KeyValuePair<string, string>(e.Key, e.Value)));
        return f;
    }

    private static async Task<ApplicationUser?> FindAsync(HealthTrackFactory f, string email)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email);
    }

    // ---- A ----------------------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow("/Account/Register")]
    [DataRow("/Account/Login")]
    public async Task PostWithoutToken_IsRejectedWith400(string url)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await client.PostAsync(url, new FormUrlEncodedContent(Valid("notoken@test.local")));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.IsNull(await FindAsync(factory, "notoken@test.local"));
    }

    // ---- B ----------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Register_OverPosting_StillCreatesActiveUnassignedClient()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await FormHelper.PostFormAsync(client, "/Account/Register", "/Account/Register",
            Valid("over@test.local", ("Role", AppRoles.Administrator), ("Roles", AppRoles.Administrator),
                ("IsActive", "false"), ("TrainerId", "someone"), ("Id", "forced-id"), ("PrivacyConsentAt", "2000-01-01")));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var user = (await FindAsync(factory, "over@test.local"))!;
        using var scope = factory.Services.CreateScope();
        var roles = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().GetRolesAsync(user);
        CollectionAssert.AreEqual(new[] { AppRoles.Client }, roles.ToArray());
        Assert.IsTrue(user.IsActive);
        Assert.IsNull(user.TrainerId);
        Assert.AreNotEqual("forced-id", user.Id);
        Assert.IsTrue(user.PrivacyConsentAt.Year > 2000);
    }

    [TestMethod]
    public async Task Login_InvalidModel_ReturnsFormWithErrors()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await FormHelper.PostFormAsync(client, "/Account/Login", "/Account/Login", [new("Email", "not-an-email"), new("Password", "")]);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsFalse(FormHelper.SetsAuthCookie(response));
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "Password"));
    }

    [TestMethod]
    public async Task AdminCreateStaff_InvalidModel_ReturnsFormAndCreatesNothing()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(AppRoles.Administrator);

        var response = await FormHelper.PostFormAsync(client, "/Admin/Users/Create", "/Admin/Users/Create",
            [new("FullName", ""), new("Email", "bad"), new("Role", "Client"), new("TemporaryPassword", "x")]);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "FullName"));
        Assert.IsNull(await FindAsync(factory, "bad"));
    }

    [TestMethod]
    public async Task ChangePassword_InvalidModel_ReturnsFormWithErrors()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(AppRoles.Client);

        var response = await FormHelper.PostFormAsync(client, "/Manage", "/Manage",
            [new("CurrentPassword", ""), new("NewPassword", "weak"), new("ConfirmPassword", "other")]);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "field-validation-error");
    }

    // ---- D: consent -------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Register_WithoutConsent_ShowsErrorAndCreatesNoAccount()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();
        var fields = Valid("noconsent@test.local").Where(f => f.Key != "PrivacyConsent").ToList();

        var response = await FormHelper.PostFormAsync(client, "/Account/Register", "/Account/Register", fields);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "PrivacyConsent"));
        Assert.IsNull(await FindAsync(factory, "noconsent@test.local"));
    }

    [TestMethod]
    public async Task Register_WithConsent_SetsConsentTimeFromServerClock()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false) { Clock = new FixedTimeProvider(Moment) };
        using var client = factory.CreateTestClient();

        // A posted timestamp must be ignored.
        var response = await FormHelper.PostFormAsync(client, "/Account/Register", "/Account/Register",
            Valid("consent@test.local", ("PrivacyConsentAt", "1999-01-01")));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual(Moment.UtcDateTime, (await FindAsync(factory, "consent@test.local"))!.PrivacyConsentAt);
    }

    [TestMethod]
    public async Task RegisterPage_ShowsPrivacyNoticeAndConsentCheckbox()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var html = await (await client.GetAsync("/Account/Register")).Content.ReadAsStringAsync();

        StringAssert.Contains(html, "never your individual entries");
        StringAssert.Contains(html, "encrypted");
        StringAssert.Matches(html, new System.Text.RegularExpressions.Regex("<input[^>]*type=\"checkbox\"[^>]*name=\"PrivacyConsent\""));
        StringAssert.Matches(html, new System.Text.RegularExpressions.Regex("<label[^>]*for=\"PrivacyConsent\""));
    }

    // ---- E: medical notice ------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow("/")]
    [DataRow("/Account/Login")]
    [DataRow("/Account/Register")]
    public async Task Footer_ShowsMedicalNotice_OnPublicPages(string url)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var html = await (await client.GetAsync(url)).Content.ReadAsStringAsync();

        StringAssert.Contains(html, ErrorPagesTests.MedicalNotice);
    }
}
