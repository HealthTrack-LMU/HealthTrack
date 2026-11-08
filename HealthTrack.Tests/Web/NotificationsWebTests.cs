using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// Component 8 wiring (REQ-FUNC-8.1, 8.4): the real /Notifications page, and reminders generated on page load.
[TestClass]
[TestCategory("Database")]
public sealed class NotificationsWebTests
{
    private static HttpClient ClientFor(HealthTrackFactory factory, string userId)
    {
        var client = factory.CreateTestClient(AppRoles.Client);
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return client;
    }

    // Gherkin: Given a signed-in user, When they open /Notifications, Then they see the real page, not "Coming soon".
    [TestMethod]
    public async Task GivenSignedInUser_WhenGetNotifications_ThenTheRealPageIsShown()
    {
        using var factory = new HealthTrackFactory();
        var userId = await factory.CreateUserAsync("note-page@test.local", "Str0ng!Pass", AppRoles.Client);
        using var client = ClientFor(factory, userId);

        var response = await client.GetAsync("/Notifications");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        StringAssert.Contains(html, "You have no notifications.");
        Assert.DoesNotContain("still being built", html);
    }

    // Gherkin: Given an Approved appointment 23 hours away, When the Client loads three pages,
    // Then exactly one APPT-24-{id} AppointmentReminder exists.
    [TestMethod]
    public async Task GivenApprovedAppointment23HoursAway_WhenClientLoadsThreePages_ThenOneReminderExists()
    {
        using var factory = new HealthTrackFactory();
        var clientId = await factory.CreateUserAsync("note-client@test.local", "Str0ng!Pass", AppRoles.Client);
        var trainerId = await factory.CreateUserAsync("note-trainer@test.local", "Str0ng!Pass", AppRoles.Trainer);
        int appointmentId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var encryption = scope.ServiceProvider.GetRequiredService<IEncryptionService>();
            var start = DateTime.UtcNow.AddHours(23);
            var appointment = new Appointment
            {
                ClientId = clientId, ProviderId = trainerId, StartUtc = start, EndUtc = start.AddMinutes(45),
                Status = AppointmentStatus.Approved, ReasonEnc = encryption.Encrypt("Check-in")
            };
            db.Appointments.Add(appointment);
            await db.SaveChangesAsync();
            appointmentId = appointment.Id;
        }

        using var client = ClientFor(factory, clientId);
        foreach (var path in new[] { "/Dashboard/Client", "/Notifications", "/Manage" })
        {
            Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode, path);
        }

        using var verify = factory.Services.CreateScope();
        var rows = await verify.ServiceProvider.GetRequiredService<ApplicationDbContext>().Notifications
            .AsNoTracking().Where(n => n.UserId == clientId && n.ReminderKey == $"APPT-24-{appointmentId}").ToListAsync();
        Assert.HasCount(1, rows);
        Assert.AreEqual(NotificationType.AppointmentReminder, rows[0].Type);
    }

    // SRS 3.8: reminders are made when a user LOADS a page. The POST that switches meals off creates none under the old setting.
    [TestMethod]
    public async Task GivenFirstRequestIsThePostThatSwitchesMealsOff_WhenThePagesLoad_ThenNoMealReminderButOthersAppear()
    {
        using var factory = new HealthTrackFactory();
        var client = await factory.CreateUserAsync("note-post-c@test.local", "Str0ng!Pass", AppRoles.Client);
        var trainer = await factory.CreateUserAsync("note-post-t@test.local", "Str0ng!Pass", AppRoles.Trainer);
        using var http = ClientFor(factory, client);
        var token = await FormHelper.GetTokenAsync(http, "/Manage");   // fetched before the user has any plan

        var today = DateOnly.FromDateTime(DateTime.Now);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var encryption = scope.ServiceProvider.GetRequiredService<IEncryptionService>();
            var diet = new DietPlan { ClientId = client, TrainerId = trainer, Title = "Cut", DailyCalorieTarget = 2000, StartDate = today.AddDays(-2), EndDate = today.AddDays(20) };
            diet.Items.Add(new DietPlanItem { MealType = MealType.Lunch, Description = "Salad" });
            var workout = new WorkoutPlan { ClientId = client, TrainerId = trainer, Title = "Legs", StartDate = today.AddDays(-2), EndDate = today.AddDays(20) };
            workout.Items.Add(new WorkoutPlanItem { DayOfWeek = today.DayOfWeek, ExerciseName = "Squats" });
            var start = DateTime.UtcNow.AddHours(23);
            db.AddRange(diet, workout, new Appointment
            {
                ClientId = client, ProviderId = trainer, StartUtc = start, EndUtc = start.AddMinutes(45),
                Status = AppointmentStatus.Approved, ReasonEnc = encryption.Encrypt("Check-in")
            });
            await db.SaveChangesAsync();
        }

        var post = await http.PostAsync("/Manage/Reminders", new FormUrlEncodedContent(
        [
            new("WorkoutReminders", "true"), new("WorkoutReminders", "false"), new("MealReminders", "false"),
            new("AppointmentReminders", "true"), new("AppointmentReminders", "false"), new("__RequestVerificationToken", token)
        ]));
        Assert.AreEqual(HttpStatusCode.Redirect, post.StatusCode);

        async Task<List<string?>> KeysAsync()
        {
            using var s = factory.Services.CreateScope();
            return await s.ServiceProvider.GetRequiredService<ApplicationDbContext>().Notifications.AsNoTracking()
                .Where(n => n.UserId == client && n.ReminderKey != null).Select(n => n.ReminderKey).ToListAsync();
        }

        Assert.IsEmpty(await KeysAsync(), "The POST must not create reminders.");
        await http.GetAsync("/Manage");

        var keys = await KeysAsync();
        Assert.IsFalse(keys.Any(k => k!.StartsWith("MEAL-")));
        Assert.IsTrue(keys.Any(k => k!.StartsWith("WORKOUT-")));
        Assert.IsTrue(keys.Any(k => k!.StartsWith("APPT-24-")));
    }
}
