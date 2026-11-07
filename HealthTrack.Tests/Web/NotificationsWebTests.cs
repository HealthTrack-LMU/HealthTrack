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
            // 23.5 h: the 24 h window opens at 23 h, and a little time passes before the first request.
            var start = DateTime.UtcNow.AddHours(23.5);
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
}
