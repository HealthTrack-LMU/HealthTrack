using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-6.5 and 6.6 through the web pages:
// the Client sees Upcoming and Past, can cancel only their own appointment at least 2 hours before the start,
// and is asked to confirm. The Trainer sees a different page.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentClientWebTests
{
    private const int Day = 1440;
    private const string Page = "/Appointments";

    private static HttpClient As(HealthTrackFactory f, string userId, string role)
    {
        var http = f.CreateTestClient(role);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    // Saves an appointment that starts the given minutes from now and returns its id.
    private static async Task<int> SeedAsync(HealthTrackFactory f, string clientId, string providerId,
        AppointmentStatus status, int minutesFromNow)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var encryption = scope.ServiceProvider.GetRequiredService<IEncryptionService>();
        var start = DateTime.UtcNow.AddMinutes(minutesFromNow);
        var appointment = new Appointment
        {
            ClientId = clientId, ProviderId = providerId,
            StartUtc = start, EndUtc = start.AddMinutes(45),
            Status = status, ReasonEnc = encryption.Encrypt("Check-in")
        };
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment.Id;
    }

    private static async Task<AppointmentStatus> StatusOfAsync(HealthTrackFactory f, int id)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return (await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id)).Status;
    }

    private static List<KeyValuePair<string, string>> IdForm(int id) => [new("id", id.ToString())];

    private static bool IsAccessDenied(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Redirect &&
        response.Headers.Location!.ToString().Contains("AccessDenied");

    // ---- Cancel ----

    [TestMethod]
    public async Task GivenOwnApprovedAppointment_WhenClientCancelsInTime_ThenItIsCancelled()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("cw-p1@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("cw-c1@test.local", "Str0ng!Pass", AppRoles.Client);
        var id = await SeedAsync(f, client, provider, AppointmentStatus.Approved, Day);
        using var http = As(f, client, AppRoles.Client);

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Cancel", IdForm(id));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.IsFalse(IsAccessDenied(response));
        Assert.AreEqual(AppointmentStatus.Cancelled, await StatusOfAsync(f, id));
    }

    // The Gherkin case through the web: 90 minutes before the start, so it stays Approved.
    [TestMethod]
    public async Task GivenStartsIn90Minutes_WhenClientCancels_ThenItStaysApproved()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("cw-p2@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("cw-c2@test.local", "Str0ng!Pass", AppRoles.Client);
        var id = await SeedAsync(f, client, provider, AppointmentStatus.Approved, 90);
        using var http = As(f, client, AppRoles.Client);

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Cancel", IdForm(id));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.IsFalse(IsAccessDenied(response));
        Assert.AreEqual(AppointmentStatus.Approved, await StatusOfAsync(f, id));
    }

    // Another client's appointment: access denied and nothing changes.
    [TestMethod]
    public async Task GivenAnotherClientsAppointment_WhenClientCancels_ThenAccessIsDenied()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("cw-p3@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var owner = await f.CreateUserAsync("cw-c3@test.local", "Str0ng!Pass", AppRoles.Client);
        var other = await f.CreateUserAsync("cw-c3b@test.local", "Str0ng!Pass", AppRoles.Client);
        var id = await SeedAsync(f, owner, provider, AppointmentStatus.Approved, Day);
        using var http = As(f, other, AppRoles.Client);

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Cancel", IdForm(id));

        Assert.IsTrue(IsAccessDenied(response));
        Assert.AreEqual(AppointmentStatus.Approved, await StatusOfAsync(f, id));
    }

    // ---- The Client page ----

    // Upcoming and Past, with a status for each, a Cancel button, and a confirmation dialog.
    [TestMethod]
    public async Task GivenClientHasAppointments_WhenTheyOpenThePage_ThenUpcomingPastStatusAndCancelAreShown()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("cw-p4@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("cw-c4@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(f, client, provider, AppointmentStatus.Approved, Day);
        await SeedAsync(f, client, provider, AppointmentStatus.Completed, -Day);
        using var http = As(f, client, AppRoles.Client);

        var html = await http.GetStringAsync(Page);

        StringAssert.Contains(html, "Upcoming");
        StringAssert.Contains(html, "Past");
        StringAssert.Contains(html, "Approved");
        StringAssert.Contains(html, "Completed");
        StringAssert.Contains(html, "/Appointments/Cancel");
        StringAssert.Contains(html, "Cancel this appointment?");
    }

    // With less than 2 hours left, there is no Cancel button at all.
    [TestMethod]
    public async Task GivenLessThan2HoursLeft_WhenClientOpensThePage_ThenThereIsNoCancelButton()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("cw-p5@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("cw-c5@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(f, client, provider, AppointmentStatus.Approved, 90);
        using var http = As(f, client, AppRoles.Client);

        var html = await http.GetStringAsync(Page);

        Assert.IsFalse(html.Contains("/Appointments/Cancel"));
    }

    // The lists differ per role: the Client sees Upcoming, the Trainer sees Pending requests.
    [TestMethod]
    public async Task GivenClientAndTrainer_WhenTheyOpenThePage_ThenEachSeesTheirOwnLists()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("cw-p6@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("cw-c6@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(f, client, provider, AppointmentStatus.Pending, Day);
        using var clientHttp = As(f, client, AppRoles.Client);
        using var trainerHttp = As(f, provider, AppRoles.Trainer);

        var clientHtml = await clientHttp.GetStringAsync(Page);
        var trainerHtml = await trainerHttp.GetStringAsync(Page);

        StringAssert.Contains(clientHtml, "Upcoming");
        Assert.IsFalse(clientHtml.Contains("Pending requests"));
        StringAssert.Contains(trainerHtml, "Pending requests");
        Assert.IsFalse(trainerHtml.Contains("Upcoming"));
    }
}