using System.Net;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-8.5: each reminder type can be switched on or off on /Manage; the password form is unaffected.
[TestClass]
[TestCategory("Database")]
public sealed partial class ReminderSettingsTests
{
    private static readonly string[] Flags = ["WorkoutReminders", "MealReminders", "AppointmentReminders"];

    private static HttpClient As(HealthTrackFactory f, string role, string userId)
    {
        var http = f.CreateTestClient(role);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    // The checkbox input for one flag, whatever the attribute order.
    private static string? Checkbox(string html, string name) =>
        new Regex($"<input(?=[^>]*type=\"checkbox\")(?=[^>]*name=\"{name}\")[^>]*>").Match(html) is { Success: true } m ? m.Value : null;

    // A real checkbox posts "true" (checked) plus the hidden "false"; an unchecked one posts only "false".
    private static List<KeyValuePair<string, string>> Form(bool workout, bool meal, bool appointment)
    {
        var fields = new List<KeyValuePair<string, string>>();
        foreach (var (name, on) in new[] { ("WorkoutReminders", workout), ("MealReminders", meal), ("AppointmentReminders", appointment) })
        {
            if (on) fields.Add(new(name, "true"));
            fields.Add(new(name, "false"));
        }

        return fields;
    }

    private static async Task<ApplicationUser> LoadAsync(HealthTrackFactory f, string id)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == id);
    }

    // 1. A new user sees three checked boxes.
    [TestMethod]
    public async Task GivenNewUser_WhenTheyOpenManage_ThenThreeCheckedReminderBoxesAreShown()
    {
        using var f = new HealthTrackFactory();
        var id = await f.CreateUserAsync("rs-new@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, AppRoles.Client, id);

        var html = await (await http.GetAsync("/Manage")).Content.ReadAsStringAsync();

        foreach (var flag in Flags)
        {
            var box = Checkbox(html, flag);
            Assert.IsNotNull(box, flag);
            StringAssert.Contains(box, "checked");
        }

        StringAssert.Contains(html, "Reminder settings");
    }

    // 2. Unchecked saves false, the others stay true, an audit row names the values.
    [TestMethod]
    public async Task GivenMealUnchecked_WhenSaved_ThenOnlyMealIsFalseAndAnAuditRowExists()
    {
        using var f = new HealthTrackFactory();
        var id = await f.CreateUserAsync("rs-save@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, AppRoles.Client, id);

        var response = await FormHelper.PostFormAsync(http, "/Manage", "/Manage/Reminders", Form(true, false, true));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var user = await LoadAsync(f, id);
        Assert.IsTrue(user.WorkoutReminders);
        Assert.IsFalse(user.MealReminders);
        Assert.IsTrue(user.AppointmentReminders);
        using var scope = f.Services.CreateScope();
        var audit = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AuditLogs
            .AsNoTracking().SingleAsync(a => a.UserId == id && a.Action == "ReminderSettingsChanged");
        Assert.AreEqual("Workout=on, Meal=off, Appointment=on", audit.Detail);
    }

    // 3. Acceptance, end to end: meal off means no MEAL- reminder on page load, the others still appear; on again brings it back.
    [TestMethod]
    public async Task GivenMealRemindersSwitchedOff_WhenThePageLoads_ThenNoMealReminderButOthersStillAppear()
    {
        using var f = new HealthTrackFactory();
        var client = await f.CreateUserAsync("rs-e2e-c@test.local", "Str0ng!Pass", AppRoles.Client);
        var trainer = await f.CreateUserAsync("rs-e2e-t@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var today = DateOnly.FromDateTime(DateTime.Now);

        // Reminders are generated before an action runs, so switch the type off first, then give the user plans.
        using var http = As(f, AppRoles.Client, client);
        await FormHelper.PostFormAsync(http, "/Manage", "/Manage/Reminders", Form(true, false, true));
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var diet = new DietPlan { ClientId = client, TrainerId = trainer, Title = "Cut", DailyCalorieTarget = 2000, StartDate = today.AddDays(-2), EndDate = today.AddDays(20) };
            diet.Items.Add(new DietPlanItem { MealType = MealType.Lunch, Description = "Salad" });
            var workout = new WorkoutPlan { ClientId = client, TrainerId = trainer, Title = "Legs", StartDate = today.AddDays(-2), EndDate = today.AddDays(20) };
            workout.Items.Add(new WorkoutPlanItem { DayOfWeek = today.DayOfWeek, ExerciseName = "Squats" });
            db.AddRange(diet, workout);
            await db.SaveChangesAsync();
        }

        await http.GetAsync("/Dashboard/Client");

        async Task<List<string?>> KeysAsync()
        {
            using var s = f.Services.CreateScope();
            return await s.ServiceProvider.GetRequiredService<ApplicationDbContext>().Notifications.AsNoTracking()
                .Where(n => n.UserId == client).Select(n => n.ReminderKey).ToListAsync();
        }

        var keys = await KeysAsync();
        Assert.IsFalse(keys.Any(k => k!.StartsWith("MEAL-")));
        Assert.IsTrue(keys.Any(k => k!.StartsWith("WORKOUT-")));

        await FormHelper.PostFormAsync(http, "/Manage", "/Manage/Reminders", Form(true, true, true));
        await http.GetAsync("/Dashboard/Client");

        Assert.IsTrue((await KeysAsync()).Any(k => k!.StartsWith("MEAL-")));
    }

    // 4. Security: token, sign-in, over-posting and other users.
    [TestMethod]
    public async Task GivenBadRequests_WhenPostingReminders_ThenNothingChangesForAnyone()
    {
        using var f = new HealthTrackFactory();
        var a = await f.CreateUserAsync("rs-sec-a@test.local", "Str0ng!Pass", AppRoles.Client);
        var b = await f.CreateUserAsync("rs-sec-b@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, AppRoles.Client, a);
        using var anonymous = f.CreateTestClient();

        var noToken = await FormHelper.PostFormAsync(http, "/Manage", "/Manage/Reminders", Form(false, false, false), withToken: false);
        var anon = await anonymous.PostAsync("/Manage/Reminders", new FormUrlEncodedContent(Form(false, false, false)));
        var extra = Form(false, true, true);
        extra.AddRange([new("IsActive", "false"), new("TrainerId", "x"), new("Email", "hacker@evil.local"), new("Id", "z")]);
        var over = await FormHelper.PostFormAsync(http, "/Manage", "/Manage/Reminders", extra);

        Assert.AreEqual(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.IsFalse(anon.IsSuccessStatusCode);
        Assert.AreEqual(HttpStatusCode.Redirect, over.StatusCode);
        var userA = await LoadAsync(f, a);
        Assert.IsFalse(userA.WorkoutReminders);   // the legitimate change was applied
        Assert.IsTrue(userA.IsActive);
        Assert.IsNull(userA.TrainerId);
        Assert.AreEqual("rs-sec-a@test.local", userA.Email);
        Assert.AreEqual(a, userA.Id);
        var userB = await LoadAsync(f, b);
        Assert.IsTrue(userB.WorkoutReminders && userB.MealReminders && userB.AppointmentReminders);
    }

    // 5. A failed password submit still shows the reminder card with the stored values.
    [TestMethod]
    public async Task GivenAFailedPasswordSubmit_WhenThePageIsShownAgain_ThenTheReminderCardShowsStoredValues()
    {
        using var f = new HealthTrackFactory();
        var id = await f.CreateUserAsync("rs-pw@test.local", "Str0ng!Pass", AppRoles.Client);
        using (var scope = f.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users
                .Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.MealReminders, false));
        }

        using var http = As(f, AppRoles.Client, id);
        var response = await FormHelper.PostFormAsync(http, "/Manage", "/Manage",
            [new("CurrentPassword", "x"), new("NewPassword", "N3wPass!Word"), new("ConfirmNewPassword", "different")]);
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        StringAssert.Contains(Checkbox(html, "WorkoutReminders")!, "checked");
        Assert.DoesNotContain("checked", Checkbox(html, "MealReminders")!);
    }
}

// 6. The model matches the snapshot: the reminder columns already exist, so this stage adds no migration.
[TestClass]
public sealed class ReminderModelSnapshotTests
{
    [TestMethod]
    public void Model_HasNoPendingChanges()
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=NeverOpened").Options);

        Assert.IsFalse(db.Database.HasPendingModelChanges());
    }
}
