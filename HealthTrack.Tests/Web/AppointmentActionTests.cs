using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-6.2, 6.3, 6.4 and BR-05: the provider approves, rejects, cancels or updates an appointment.
// A Client may not use these actions, and a time conflict leaves the status unchanged.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentActionTests
{
    private static readonly DateTime Day = DateTime.Today.AddDays(1);

    // A time tomorrow (server local time) as UTC, the way the app stores it.
    private static DateTime Slot(int hour, int minute = 0) =>
        DateTime.SpecifyKind(Day.AddHours(hour).AddMinutes(minute), DateTimeKind.Local).ToUniversalTime();

    // Makes an HTTP client that acts as a specific user with a specific role.
    private static HttpClient As(HealthTrackFactory f, string userId, string role)
    {
        var http = f.CreateTestClient(role);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    // Saves one appointment straight into the database and returns its id.
    // The reason is stored encrypted, like the real app does.
    private static async Task<int> SeedAsync(HealthTrackFactory f, string clientId, string providerId,
        DateTime startUtc, DateTime endUtc, AppointmentStatus status)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var encryption = scope.ServiceProvider.GetRequiredService<IEncryptionService>();
        var appointment = new Appointment
        {
            ClientId = clientId, ProviderId = providerId,
            StartUtc = startUtc, EndUtc = endUtc, Status = status,
            ReasonEnc = encryption.Encrypt("Check-in")
        };
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment.Id;
    }

    private static async Task<Appointment> LoadAsync(HealthTrackFactory f, int id)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id);
    }

    private static List<KeyValuePair<string, string>> IdForm(int id) => [new("id", id.ToString())];

    // Forbid sends the user to the access denied page.
    private static bool IsAccessDenied(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Redirect &&
        response.Headers.Location!.ToString().Contains("AccessDenied");

    // The page that holds the forms, used to read the anti-forgery token.
    private const string Page = "/Appointments";

    // ---- Approve ----

    [TestMethod]
    public async Task GivenPendingRequest_WhenProviderApproves_ThenItIsApproved()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("aa-p1@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("aa-c1@test.local", "Str0ng!Pass", AppRoles.Client);
        var id = await SeedAsync(f, client, provider, Slot(10), Slot(11), AppointmentStatus.Pending);
        using var http = As(f, provider, AppRoles.Trainer);

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Approve", IdForm(id));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual(AppointmentStatus.Approved, (await LoadAsync(f, id)).Status);
    }

    // The Gherkin conflict: the second request overlaps an Approved one, so it stays Pending.
    [TestMethod]
    public async Task GivenOverlapWithApproved_WhenProviderApproves_ThenItStaysPending()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("aa-p2@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("aa-c2@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(f, client, provider, Slot(10), Slot(11), AppointmentStatus.Approved);
        var id = await SeedAsync(f, client, provider, Slot(10, 30), Slot(11), AppointmentStatus.Pending);
        using var http = As(f, provider, AppRoles.Trainer);

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Approve", IdForm(id));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual(AppointmentStatus.Pending, (await LoadAsync(f, id)).Status);
    }

    // A Client must not approve, even their own request.
    [TestMethod]
    public async Task GivenClient_WhenTryingToApprove_ThenAccessIsDeniedAndStatusIsUnchanged()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("aa-p3@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("aa-c3@test.local", "Str0ng!Pass", AppRoles.Client);
        var id = await SeedAsync(f, client, provider, Slot(10), Slot(11), AppointmentStatus.Pending);
        using var http = As(f, client, AppRoles.Client);

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Approve", IdForm(id));

        Assert.IsTrue(IsAccessDenied(response));
        Assert.AreEqual(AppointmentStatus.Pending, (await LoadAsync(f, id)).Status);
    }

    // ---- Reject and Cancel ----

    [TestMethod]
    public async Task GivenPendingRequest_WhenProviderRejects_ThenItIsRejected()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("aa-p4@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("aa-c4@test.local", "Str0ng!Pass", AppRoles.Client);
        var id = await SeedAsync(f, client, provider, Slot(10), Slot(11), AppointmentStatus.Pending);
        using var http = As(f, provider, AppRoles.Trainer);

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Reject", IdForm(id));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual(AppointmentStatus.Rejected, (await LoadAsync(f, id)).Status);
    }

    [TestMethod]
    public async Task GivenApprovedAppointment_WhenProviderCancels_ThenItIsCancelled()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("aa-p5@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("aa-c5@test.local", "Str0ng!Pass", AppRoles.Client);
        var id = await SeedAsync(f, client, provider, Slot(10), Slot(11), AppointmentStatus.Approved);
        using var http = As(f, provider, AppRoles.Trainer);

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Cancel", IdForm(id));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual(AppointmentStatus.Cancelled, (await LoadAsync(f, id)).Status);
    }

    // ---- Update ----

    private static List<KeyValuePair<string, string>> UpdateForm(int id, string time) =>
        [new("id", id.ToString()), new("Date", DateOnly.FromDateTime(Day).ToString("yyyy-MM-dd")),
         new("Time", time), new("Note", "Moved to a later slot")];

    [TestMethod]
    public async Task GivenApprovedAppointment_WhenProviderMovesIt_ThenTheNewTimeIsSaved()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("aa-p6@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("aa-c6@test.local", "Str0ng!Pass", AppRoles.Client);
        var id = await SeedAsync(f, client, provider, Slot(10), Slot(11), AppointmentStatus.Approved);
        using var http = As(f, provider, AppRoles.Trainer);

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Update", UpdateForm(id, "14:00"));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var saved = await LoadAsync(f, id);
        Assert.AreEqual(Slot(14), saved.StartUtc);
        Assert.AreEqual(Slot(15), saved.EndUtc);
        Assert.AreEqual("Moved to a later slot", saved.ProviderNote);
    }

    // Moving onto another Approved appointment is refused and the time stays the same.
    [TestMethod]
    public async Task GivenMoveWouldOverlap_WhenProviderUpdates_ThenTheTimeIsNotChanged()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("aa-p7@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("aa-c7@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(f, client, provider, Slot(14), Slot(15), AppointmentStatus.Approved);
        var id = await SeedAsync(f, client, provider, Slot(10), Slot(11), AppointmentStatus.Approved);
        using var http = As(f, provider, AppRoles.Trainer);

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Update", UpdateForm(id, "14:30"));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual(Slot(10), (await LoadAsync(f, id)).StartUtc);
    }

    // ---- The Trainer page ----

    // The pending request shows on the Trainer's page with Approve and Reject buttons.
    [TestMethod]
    public async Task GivenPendingRequest_WhenTrainerOpensTheAppointmentsPage_ThenItIsListedWithApproveAndReject()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("aa-p8@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await f.CreateUserAsync("aa-c8@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(f, client, provider, Slot(10), Slot(11), AppointmentStatus.Pending);
        using var http = As(f, provider, AppRoles.Trainer);

        var html = await http.GetStringAsync(Page);

        StringAssert.Contains(html, "Pending requests");
        StringAssert.Contains(html, "/Appointments/Approve");
        StringAssert.Contains(html, "/Appointments/Reject");
    }
}