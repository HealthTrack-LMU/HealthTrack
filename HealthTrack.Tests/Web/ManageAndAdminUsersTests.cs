using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>Stage 3: change password (REQ-FUNC-1.8) and Administrator-created staff accounts (REQ-FUNC-1.3), real cookie flow.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class ManageAndAdminUsersTests
{
    private const string OldPass = "0ldPass!Word";
    private const string NewPass = "N3wPass!Word";
    private const string TempPass = "T3mp!Passw0rd";

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient c, string email, string password) =>
        await FormHelper.PostFormAsync(c, "/Account/Login", "/Account/Login",
            [new("Email", email), new("Password", password), new("RememberMe", "false")]);

    private static async Task<bool> CanLoginAsync(HealthTrackFactory f, string email, string password)
    {
        using var client = f.CreateTestClient();
        return FormHelper.SetsAuthCookie(await LoginAsync(client, email, password));
    }

    private static async Task<HttpClient> SignedInAsync(HealthTrackFactory f, string email, string password, string role)
    {
        await f.CreateUserAsync(email, password, role);
        var client = f.CreateTestClient();
        Assert.IsTrue(FormHelper.SetsAuthCookie(await LoginAsync(client, email, password)));
        return client;
    }

    private static Task<HttpResponseMessage> ChangePassword(HttpClient c, string current, string next, string confirm) =>
        FormHelper.PostFormAsync(c, "/Manage", "/Manage",
            [new("CurrentPassword", current), new("NewPassword", next), new("ConfirmNewPassword", confirm)]);

    private static async Task<List<AuditLog>> AuditRows(HealthTrackFactory f)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AuditLogs.AsNoTracking().ToListAsync();
    }

    private static List<KeyValuePair<string, string>> Staff(string email, string role, string specialty = "", string password = TempPass) =>
    [
        new("FullName", "New Staff"), new("Email", email), new("Role", role),
        new("Specialty", specialty), new("TemporaryPassword", password)
    ];

    private static Task<HttpResponseMessage> CreateStaff(HttpClient c, List<KeyValuePair<string, string>> fields, bool withToken = true) =>
        FormHelper.PostFormAsync(c, "/Admin/Users/Create", "/Admin/Users/Create", fields, withToken);

    private static async Task<int> UserCount(HealthTrackFactory f, string email)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().Users.CountAsync(u => u.Email == email);
    }

    // ---- Change password ----

    [TestMethod]
    public async Task ChangePassword_WrongCurrent_ShowsInlineError_KeepsPassword_AuditsFailure()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = await SignedInAsync(factory, "pw1@test.local", OldPass, AppRoles.Client);

        var response = await ChangePassword(client, "Wr0ng!Current", NewPass, NewPass);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "CurrentPassword"));
        Assert.IsTrue(await CanLoginAsync(factory, "pw1@test.local", OldPass));
        Assert.IsFalse(await CanLoginAsync(factory, "pw1@test.local", NewPass));
        Assert.IsTrue((await AuditRows(factory)).Any(a => a.Action == "ChangePasswordFailed"));
    }

    [TestMethod]
    public async Task ChangePassword_Correct_SwitchesPassword_StaysSignedIn_AuditsSuccess()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = await SignedInAsync(factory, "pw2@test.local", OldPass, AppRoles.Client);

        var response = await ChangePassword(client, OldPass, NewPass, NewPass);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.IsTrue(await CanLoginAsync(factory, "pw2@test.local", NewPass));
        Assert.IsFalse(await CanLoginAsync(factory, "pw2@test.local", OldPass));
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync("/Manage")).StatusCode);
        Assert.IsTrue((await AuditRows(factory)).Any(a => a.Action == "ChangePassword"));
    }

    [TestMethod]
    [DataRow("abc", "abc", "NewPassword")]
    [DataRow("N3wPass!Word", "Different1!", "ConfirmNewPassword")]
    public async Task ChangePassword_RuleOrMismatch_IsRejected_NoChange(string next, string confirm, string errorField)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = await SignedInAsync(factory, "pw3@test.local", OldPass, AppRoles.Client);

        var response = await ChangePassword(client, OldPass, next, confirm);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), errorField));
        Assert.IsTrue(await CanLoginAsync(factory, "pw3@test.local", OldPass));
    }

    [TestMethod]
    public async Task Manage_Anonymous_RedirectsToLogin()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var get = await client.GetAsync("/Manage");
        var post = await client.PostAsync("/Manage", new FormUrlEncodedContent([new KeyValuePair<string, string>("CurrentPassword", "x")]));

        Assert.AreEqual(HttpStatusCode.Redirect, get.StatusCode);
        Assert.StartsWith("/Account/Login", get.Headers.Location!.PathAndQuery);
        Assert.AreEqual(HttpStatusCode.Redirect, post.StatusCode);
        Assert.StartsWith("/Account/Login", post.Headers.Location!.PathAndQuery);
    }

    [TestMethod]
    public async Task ChangePassword_NeverLogsOrAuditsPasswords()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = await SignedInAsync(factory, "pw5@test.local", OldPass, AppRoles.Client);

        await ChangePassword(client, "Wr0ng!Current", NewPass, NewPass);
        await ChangePassword(client, OldPass, NewPass, NewPass);

        var texts = (await AuditRows(factory)).SelectMany(a => new[] { a.Action, a.Detail ?? "" })
            .Concat(factory.Logs.Entries.Select(e => e.Message + e.Exception));
        foreach (var text in texts)
        {
            Assert.DoesNotContain(OldPass, text);
            Assert.DoesNotContain(NewPass, text);
            Assert.DoesNotContain("Wr0ng!Current", text);
        }
    }

    [TestMethod]
    public async Task ChangePassword_WithoutAntiforgeryToken_IsRejected()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = await SignedInAsync(factory, "pw6@test.local", OldPass, AppRoles.Client);

        var response = await FormHelper.PostFormAsync(client, "/Manage", "/Manage",
            [new("CurrentPassword", OldPass), new("NewPassword", NewPass), new("ConfirmNewPassword", NewPass)], withToken: false);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.IsTrue(await CanLoginAsync(factory, "pw6@test.local", OldPass));
    }

    // ---- Admin creates staff ----

    [TestMethod]
    [DataRow(AppRoles.Client)]
    [DataRow(AppRoles.Trainer)]
    public async Task AdminCreate_NonAdministrator_IsSentToAccessDenied_Then403(string role)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = await SignedInAsync(factory, $"{role}@test.local", OldPass, role);

        var response = await client.GetAsync("/Admin/Users/Create");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Error/AccessDenied", response.Headers.Location!.PathAndQuery);
        var denied = await client.GetAsync(response.Headers.Location);
        Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [TestMethod]
    public async Task AdminCreate_Anonymous_RedirectsToLogin()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await client.GetAsync("/Admin/Users/Create");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/Login", response.Headers.Location!.PathAndQuery);
    }

    [TestMethod]
    public async Task AdminCreate_Trainer_StoresRoleSpecialtyActive_AndTrainerCanLogIn()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var admin = await SignedInAsync(factory, "boss@test.local", OldPass, AppRoles.Administrator);
        Assert.AreEqual(HttpStatusCode.OK, (await admin.GetAsync("/Admin/Users/Create")).StatusCode);

        var response = await CreateStaff(admin, Staff("coach@test.local", AppRoles.Trainer, "Strength"));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync("coach@test.local"))!;
            CollectionAssert.AreEqual(new[] { AppRoles.Trainer }, (await users.GetRolesAsync(user)).ToArray());
            Assert.AreEqual("Strength", user.Specialty);
            Assert.IsTrue(user.IsActive);
        }

        using var trainer = factory.CreateTestClient();
        var login = await LoginAsync(trainer, "coach@test.local", TempPass);
        Assert.IsTrue(FormHelper.SetsAuthCookie(login));
        Assert.AreEqual("/Dashboard/Trainer", login.Headers.Location!.OriginalString);
    }

    [TestMethod]
    public async Task AdminCreate_Administrator_NoSpecialty_StoresNone()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var admin = await SignedInAsync(factory, "boss2@test.local", OldPass, AppRoles.Administrator);

        var response = await CreateStaff(admin, Staff("second@test.local", AppRoles.Administrator, "Ignored"));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync("second@test.local"))!;
        CollectionAssert.AreEqual(new[] { AppRoles.Administrator }, (await users.GetRolesAsync(user)).ToArray());
        Assert.IsNull(user.Specialty);
    }

    [TestMethod]
    public async Task AdminCreate_TrainerWithoutSpecialty_IsRejected()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var admin = await SignedInAsync(factory, "boss3@test.local", OldPass, AppRoles.Administrator);

        var response = await CreateStaff(admin, Staff("nospec@test.local", AppRoles.Trainer));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "Specialty"));
        Assert.AreEqual(0, await UserCount(factory, "nospec@test.local"));
    }

    [TestMethod]
    [DataRow(AppRoles.Client)]
    [DataRow("Superuser")]
    [DataRow("")]
    public async Task AdminCreate_DisallowedRole_IsRejected(string role)
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var admin = await SignedInAsync(factory, "boss4@test.local", OldPass, AppRoles.Administrator);

        var response = await CreateStaff(admin, Staff("badrole@test.local", role, "Strength"));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "Role"));
        Assert.AreEqual(0, await UserCount(factory, "badrole@test.local"));
    }

    [TestMethod]
    public async Task AdminCreate_DuplicateEmail_And_WeakPassword_AreRejected()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var admin = await SignedInAsync(factory, "boss5@test.local", OldPass, AppRoles.Administrator);
        await factory.CreateUserAsync("taken@test.local", OldPass, AppRoles.Client);

        var duplicate = await CreateStaff(admin, Staff("taken@test.local", AppRoles.Trainer, "Yoga"));
        var weak = await CreateStaff(admin, Staff("weak@test.local", AppRoles.Trainer, "Yoga", "abc"));

        Assert.IsTrue(FormHelper.HasFieldError(await duplicate.Content.ReadAsStringAsync(), "Email"));
        Assert.IsTrue(FormHelper.HasFieldError(await weak.Content.ReadAsStringAsync(), "TemporaryPassword"));
        Assert.AreEqual(1, await UserCount(factory, "taken@test.local"));
        Assert.AreEqual(0, await UserCount(factory, "weak@test.local"));
    }

    [TestMethod]
    public async Task AdminCreate_RoleAssignmentFails_RollsBack_NoOrphanUser()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var admin = await SignedInAsync(factory, "boss6@test.local", OldPass, AppRoles.Administrator);
        using (var scope = factory.Services.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.IsTrue((await roles.DeleteAsync((await roles.FindByNameAsync(AppRoles.Trainer))!)).Succeeded);
        }

        var response = await CreateStaff(admin, Staff("orphan@test.local", AppRoles.Trainer, "Yoga"));

        Assert.AreNotEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual(0, await UserCount(factory, "orphan@test.local"));
    }

    [TestMethod]
    public async Task AdminCreate_WritesAuditRow_WithoutPasswordOrEmail()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        var adminId = await factory.CreateUserAsync("boss7@test.local", OldPass, AppRoles.Administrator);
        using var admin = factory.CreateTestClient();
        await LoginAsync(admin, "boss7@test.local", OldPass);

        await CreateStaff(admin, Staff("audited@test.local", AppRoles.Trainer, "Yoga"));

        var row = (await AuditRows(factory)).Single(a => a.Action == "AdminCreateUser");
        Assert.AreEqual(adminId, row.UserId);
        Assert.IsNotNull(row.Detail);
        Assert.DoesNotContain(TempPass, row.Detail);
        Assert.DoesNotContain("audited@test.local", row.Detail);
        Assert.Contains(AppRoles.Trainer, row.Detail);
        foreach (var entry in factory.Logs.Entries)
        {
            Assert.DoesNotContain(TempPass, entry.Message);
        }
    }

    [TestMethod]
    public async Task AdminCreate_WithoutAntiforgeryToken_IsRejected()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var admin = await SignedInAsync(factory, "boss8@test.local", OldPass, AppRoles.Administrator);

        var response = await CreateStaff(admin, Staff("notoken@test.local", AppRoles.Trainer, "Yoga"), withToken: false);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual(0, await UserCount(factory, "notoken@test.local"));
    }
}
