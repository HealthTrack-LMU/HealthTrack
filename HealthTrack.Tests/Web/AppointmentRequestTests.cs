using System.ComponentModel.DataAnnotations;
using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-6.1 and 6.2, Gherkin:
//   Given a Client selects a date in the past
//   When the request is submitted
//   Then it is rejected and no appointment is saved
// Also: duration 30/45/60 only, reason required (max 500) and stored encrypted,
// saved as Pending in UTC, and the provider is notified.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentRequestTests
{
    // Runs the data annotation rules on a model, the same way MVC does on form submit.
    private static List<ValidationResult> Validate(object model)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
        return results;
    }

    private static bool HasErrorFor(IEnumerable<ValidationResult> results, string member) =>
        results.Any(r => r.MemberNames.Contains(member));

    private static readonly DateOnly Tomorrow = DateOnly.FromDateTime(DateTime.Today.AddDays(1));

    // A valid request to start from. Each test then breaks one field.
    private static AppointmentRequestViewModel ValidRequest() => new()
    {
        ProviderId = "some-provider", Date = Tomorrow, Time = new TimeOnly(10, 0),
        DurationMinutes = 45, Reason = "Review deadlift form"
    };

    // ---- Validation rules (no database needed) ----

    [TestMethod]
    [DataRow(-1)]
    [DataRow(-30)]
    public void GivenPastDate_WhenSubmitted_ThenItIsRejected(int daysAgo)
    {
        var request = ValidRequest();
        request.Date = DateOnly.FromDateTime(DateTime.Today.AddDays(daysAgo));

        Assert.IsTrue(HasErrorFor(Validate(request), nameof(AppointmentRequestViewModel.Date)));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(15)]
    [DataRow(90)]
    public void GivenDurationNotAllowed_WhenSubmitted_ThenItIsRejected(int minutes)
    {
        var request = ValidRequest();
        request.DurationMinutes = minutes;

        Assert.IsTrue(HasErrorFor(Validate(request), nameof(AppointmentRequestViewModel.DurationMinutes)));
    }

    [TestMethod]
    [DataRow(30)]
    [DataRow(45)]
    [DataRow(60)]
    public void GivenAllowedDuration_WhenSubmitted_ThenItIsAccepted(int minutes)
    {
        var request = ValidRequest();
        request.DurationMinutes = minutes;

        Assert.IsEmpty(Validate(request));
    }

    [TestMethod]
    public void GivenNoReason_WhenSubmitted_ThenItIsRejected()
    {
        var request = ValidRequest();
        request.Reason = "";

        Assert.IsTrue(HasErrorFor(Validate(request), nameof(AppointmentRequestViewModel.Reason)));
    }

    [TestMethod]
    public void GivenReasonOver500Characters_WhenSubmitted_ThenItIsRejected()
    {
        var request = ValidRequest();
        request.Reason = new string('a', 501);

        Assert.IsTrue(HasErrorFor(Validate(request), nameof(AppointmentRequestViewModel.Reason)));
    }

    [TestMethod]
    public void GivenNoProvider_WhenSubmitted_ThenItIsRejected()
    {
        var request = ValidRequest();
        request.ProviderId = "";

        Assert.IsTrue(HasErrorFor(Validate(request), nameof(AppointmentRequestViewModel.ProviderId)));
    }

    [TestMethod]
    public void GivenValidRequest_WhenSubmitted_ThenItIsAccepted()
    {
        Assert.IsEmpty(Validate(ValidRequest()));
    }

    // ---- Web behaviour (real database) ----

    private static List<KeyValuePair<string, string>> RequestForm(string providerId, DateOnly date) =>
    [
        new("ProviderId", providerId), new("Date", date.ToString("yyyy-MM-dd")), new("Time", "10:00"),
        new("DurationMinutes", "45"), new("Reason", "Review deadlift form")
    ];

    // Makes an HTTP client that acts as a specific user.
    private static HttpClient As(HealthTrackFactory f, string userId)
    {
        var http = f.CreateTestClient(AppRoles.Client);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    // The Gherkin scenario: a past date shows an error and nothing is saved.
    [TestMethod]
    public async Task GivenPastDate_WhenClientSubmitsTheForm_ThenErrorIsShownAndNoAppointmentIsSaved()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("ar-p1@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var clientId = await f.CreateUserAsync("ar-c1@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);
        var yesterday = DateOnly.FromDateTime(DateTime.Today.AddDays(-1));

        var response = await FormHelper.PostFormAsync(http, "/Appointments/Create", "/Appointments/Create", RequestForm(provider, yesterday));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "Date"));
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(0, await db.Appointments.CountAsync(a => a.ClientId == clientId));
    }

    // A valid request is saved as Pending, in UTC, with the reason stored encrypted.
    [TestMethod]
    public async Task GivenValidRequest_WhenClientSubmits_ThenItIsSavedAsPendingWithEncryptedReason()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("ar-p2@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var clientId = await f.CreateUserAsync("ar-c2@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/Appointments/Create", "/Appointments/Create", RequestForm(provider, Tomorrow));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = await db.Appointments.AsNoTracking().SingleAsync(a => a.ClientId == clientId);
        Assert.AreEqual(AppointmentStatus.Pending, saved.Status);
        Assert.AreEqual(clientId, saved.ClientId);
        Assert.AreEqual(provider, saved.ProviderId);
        Assert.IsFalse(string.IsNullOrEmpty(saved.ReasonEnc));
        Assert.IsFalse(saved.ReasonEnc.Contains("deadlift"));

        // The times are stored in UTC: the typed local time 10:00 converted, and 45 minutes long.
        var localStart = DateTime.SpecifyKind(Tomorrow.ToDateTime(new TimeOnly(10, 0)), DateTimeKind.Local);
        Assert.AreEqual(localStart.ToUniversalTime(), saved.StartUtc);
        Assert.AreEqual(TimeSpan.FromMinutes(45), saved.EndUtc - saved.StartUtc);
    }

    // The provider gets a notification about the new request.
    [TestMethod]
    public async Task GivenValidRequest_WhenClientSubmits_ThenTheProviderIsNotified()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("ar-p3@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var clientId = await f.CreateUserAsync("ar-c3@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);

        await FormHelper.PostFormAsync(http, "/Appointments/Create", "/Appointments/Create", RequestForm(provider, Tomorrow));

        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.IsTrue(await db.Notifications.AnyAsync(n => n.UserId == provider));
    }

    // The provider must be a Trainer. A made-up or client id in the form is refused.
    [TestMethod]
    public async Task GivenProviderWhoIsNotATrainer_WhenSubmitted_ThenItIsRejectedAndNothingIsSaved()
    {
        using var f = new HealthTrackFactory();
        var notATrainer = await f.CreateUserAsync("ar-c4b@test.local", "Str0ng!Pass", AppRoles.Client);
        var clientId = await f.CreateUserAsync("ar-c4@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/Appointments/Create", "/Appointments/Create", RequestForm(notATrainer, Tomorrow));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "ProviderId"));
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(0, await db.Appointments.CountAsync(a => a.ClientId == clientId));
    }

    // REQ-NF-RELY-5.4: the request and the provider's alert are saved together; if the alert fails, no appointment is kept.
    [TestMethod]
    public async Task GivenNotificationsAreBlocked_WhenClientRequests_ThenNoAppointmentIsKeptAndAFriendlyErrorIsShown()
    {
        using var f = new HealthTrackFactory();
        var provider = await f.CreateUserAsync("ar-p9@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var clientId = await f.CreateUserAsync("ar-c9@test.local", "Str0ng!Pass", AppRoles.Client);
        using (var scope = f.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.ExecuteSqlRawAsync(
                "ALTER TABLE [Notifications] WITH NOCHECK ADD CONSTRAINT [CK_Test_NoNotes] CHECK ([Id] < 0)");
        }

        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/Appointments/Create", "/Appointments/Create", RequestForm(provider, Tomorrow));
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        StringAssert.Contains(html, "could not be saved");
        Assert.DoesNotContain("Exception", html);
        using var verify = f.Services.CreateScope();
        Assert.AreEqual(0, await verify.ServiceProvider.GetRequiredService<ApplicationDbContext>().Appointments.CountAsync(a => a.ClientId == clientId));
    }
}