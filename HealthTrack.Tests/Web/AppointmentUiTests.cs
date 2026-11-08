using System.Net;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-6.1 to 6.7, SRS 4.1: success messages, provider notes, Complete, status badges, confirmation dialogs
// and the shared request form (validation attributes) on the Appointments pages.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentUiTests
{
    private const string Page = "/Appointments";
    private static readonly DateTime Day = DateTime.Today.AddDays(1);

    // A time tomorrow (server local time) as UTC, the way the app stores it.
    private static DateTime Slot(int hour, int minute = 0) =>
        DateTime.SpecifyKind(Day.AddHours(hour).AddMinutes(minute), DateTimeKind.Local).ToUniversalTime();

    private static HttpClient As(HealthTrackFactory f, string userId, string role)
    {
        var http = f.CreateTestClient(role);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    private static async Task<int> SeedAsync(HealthTrackFactory f, string clientId, string providerId,
        DateTime startUtc, DateTime endUtc, AppointmentStatus status, string? note = null)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var encryption = scope.ServiceProvider.GetRequiredService<IEncryptionService>();
        var appointment = new Appointment
        {
            ClientId = clientId, ProviderId = providerId, StartUtc = startUtc, EndUtc = endUtc, Status = status,
            ReasonEnc = encryption.Encrypt("Check-in")!, ProviderNote = note
        };
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment.Id;
    }

    // An appointment that started the given minutes ago and lasts 45 minutes.
    private static Task<int> SeedStartedAsync(HealthTrackFactory f, string clientId, string providerId,
        int minutesAgo, AppointmentStatus status)
    {
        var start = DateTime.UtcNow.AddMinutes(-minutesAgo);
        return SeedAsync(f, clientId, providerId, start, start.AddMinutes(45), status);
    }

    private static async Task<Appointment> LoadAsync(HealthTrackFactory f, int id)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id);
    }

    private static List<KeyValuePair<string, string>> IdForm(int id, string? note = null)
    {
        var form = new List<KeyValuePair<string, string>> { new("id", id.ToString()) };
        if (note is not null) form.Add(new("note", note));
        return form;
    }

    private static async Task<string> Follow(HttpClient http, HttpResponseMessage redirect)
    {
        Assert.AreEqual(HttpStatusCode.Redirect, redirect.StatusCode);
        return await (await http.GetAsync(redirect.Headers.Location!)).Content.ReadAsStringAsync();
    }

    private static bool IsAccessDenied(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Redirect &&
        response.Headers.Location!.ToString().Contains("AccessDenied");

    private static Task<string> GetPageAsync(HttpClient http) => http.GetStringAsync(Page);

    // The HTML of one dialog, from its opening tag to </dialog>.
    private static string Dialog(string html, string id)
    {
        var m = Regex.Match(html, $"<dialog id=\"{id}\".*?</dialog>", RegexOptions.Singleline);
        Assert.IsTrue(m.Success, $"No dialog {id} on the page.");
        return m.Value;
    }

    private sealed class World : IDisposable
    {
        public HealthTrackFactory F { get; } = new();
        public string Provider { get; private set; } = "";
        public string Other { get; private set; } = "";
        public string Client { get; private set; } = "";

        public static async Task<World> CreateAsync()
        {
            var w = new World();
            w.Provider = await w.F.CreateUserAsync("ui-p@test.local", "Str0ng!Pass", AppRoles.Trainer);
            w.Other = await w.F.CreateUserAsync("ui-p2@test.local", "Str0ng!Pass", AppRoles.Trainer);
            w.Client = await w.F.CreateUserAsync("ui-c@test.local", "Str0ng!Pass", AppRoles.Client);
            return w;
        }

        public HttpClient AsProvider() => As(F, Provider, AppRoles.Trainer);
        public HttpClient AsClient() => As(F, Client, AppRoles.Client);

        public void Dispose() => F.Dispose();
    }

    // ---- 1. Success messages ----

    [TestMethod]
    public async Task GivenTrainerApproves_WhenRedirected_ThenThePageShowsTheSuccessText()
    {
        using var w = await World.CreateAsync();
        var id = await SeedAsync(w.F, w.Client, w.Provider, Slot(10), Slot(11), AppointmentStatus.Pending);
        using var http = w.AsProvider();

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Approve", IdForm(id));

        StringAssert.Contains(await Follow(http, response), "Appointment approved.");
    }

    [TestMethod]
    public async Task GivenClientRequests_WhenRedirected_ThenThePageShowsTheSuccessText()
    {
        using var w = await World.CreateAsync();
        using var http = w.AsClient();
        var form = new List<KeyValuePair<string, string>>
        {
            new("ProviderId", w.Provider), new("Date", DateOnly.FromDateTime(Day).ToString("yyyy-MM-dd")),
            new("Time", "10:00"), new("DurationMinutes", "45"), new("Reason", "Check-in")
        };

        var response = await FormHelper.PostFormAsync(http, Page, "/Appointments/Create", form);

        StringAssert.Contains(await Follow(http, response), "Appointment requested, waiting for approval.");
    }

    // ---- 2. Reject with a note ----

    [TestMethod]
    public async Task GivenRejectWithNote_WhenPosted_ThenNoteIsSavedAndTheClientSeesIt()
    {
        using var w = await World.CreateAsync();
        var id = await SeedAsync(w.F, w.Client, w.Provider, Slot(10), Slot(11), AppointmentStatus.Pending);
        using var trainer = w.AsProvider();

        var response = await FormHelper.PostFormAsync(trainer, Page, "/Appointments/Reject", IdForm(id, "Fully booked that day"));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var saved = await LoadAsync(w.F, id);
        Assert.AreEqual(AppointmentStatus.Rejected, saved.Status);
        Assert.AreEqual("Fully booked that day", saved.ProviderNote);
        using var client = w.AsClient();
        StringAssert.Contains(await GetPageAsync(client), "Fully booked that day");
    }

    [TestMethod]
    public async Task GivenRejectNoteOf501Characters_WhenPosted_ThenErrorBannerShowsAndStatusStaysPending()
    {
        using var w = await World.CreateAsync();
        var id = await SeedAsync(w.F, w.Client, w.Provider, Slot(10), Slot(11), AppointmentStatus.Pending);
        using var trainer = w.AsProvider();

        var response = await FormHelper.PostFormAsync(trainer, Page, "/Appointments/Reject", IdForm(id, new string('x', 501)));

        var html = await Follow(trainer, response);
        StringAssert.Contains(html, "apt-banner");
        StringAssert.Contains(html, "The note can be at most 500 characters.");
        Assert.AreEqual(AppointmentStatus.Pending, (await LoadAsync(w.F, id)).Status);
    }

    // ---- 3. Cancel with a note ----

    [TestMethod]
    public async Task GivenProviderCancelsWithNote_WhenPosted_ThenCancelledAndNoteSaved()
    {
        using var w = await World.CreateAsync();
        var id = await SeedAsync(w.F, w.Client, w.Provider, Slot(10), Slot(11), AppointmentStatus.Approved);
        using var trainer = w.AsProvider();

        await FormHelper.PostFormAsync(trainer, Page, "/Appointments/Cancel", IdForm(id, "Provider unwell"));

        var saved = await LoadAsync(w.F, id);
        Assert.AreEqual(AppointmentStatus.Cancelled, saved.Status);
        Assert.AreEqual("Provider unwell", saved.ProviderNote);
    }

    [TestMethod]
    public async Task GivenClientCancelsWithANoteField_WhenPosted_ThenProviderNoteStaysNull()
    {
        using var w = await World.CreateAsync();
        var id = await SeedAsync(w.F, w.Client, w.Provider, Slot(10), Slot(11), AppointmentStatus.Approved);
        using var client = w.AsClient();

        await FormHelper.PostFormAsync(client, Page, "/Appointments/Cancel", IdForm(id, "sneaky note"));

        var saved = await LoadAsync(w.F, id);
        Assert.AreEqual(AppointmentStatus.Cancelled, saved.Status);
        Assert.IsNull(saved.ProviderNote);
    }

    // ---- 4. Complete ----

    [TestMethod]
    public async Task GivenStartedApproved_WhenTrainerCompletes_ThenCompletedAndMessageShown()
    {
        using var w = await World.CreateAsync();
        var id = await SeedStartedAsync(w.F, w.Client, w.Provider, 10, AppointmentStatus.Approved);
        using var trainer = w.AsProvider();

        var response = await FormHelper.PostFormAsync(trainer, Page, "/Appointments/Complete", IdForm(id));

        Assert.AreEqual(AppointmentStatus.Completed, (await LoadAsync(w.F, id)).Status);
        StringAssert.Contains(await Follow(trainer, response), "Appointment marked as completed.");
    }

    [TestMethod]
    public async Task GivenFutureApproved_WhenTrainerCompletes_ThenItStaysApprovedWithAnErrorBanner()
    {
        using var w = await World.CreateAsync();
        var id = await SeedAsync(w.F, w.Client, w.Provider, Slot(10), Slot(11), AppointmentStatus.Approved);
        using var trainer = w.AsProvider();

        var response = await FormHelper.PostFormAsync(trainer, Page, "/Appointments/Complete", IdForm(id));

        Assert.AreEqual(AppointmentStatus.Approved, (await LoadAsync(w.F, id)).Status);
        var html = await Follow(trainer, response);
        StringAssert.Contains(html, "apt-banner");
        StringAssert.Contains(html, "can only be marked completed after it has started");
    }

    [TestMethod]
    public async Task GivenClientOrOtherTrainer_WhenCompleting_ThenAccessIsDeniedAndStatusUnchanged()
    {
        using var w = await World.CreateAsync();
        var id = await SeedStartedAsync(w.F, w.Client, w.Provider, 10, AppointmentStatus.Approved);
        using var client = w.AsClient();
        using var other = As(w.F, w.Other, AppRoles.Trainer);

        var byClient = await FormHelper.PostFormAsync(client, Page, "/Appointments/Complete", IdForm(id));
        var byOther = await FormHelper.PostFormAsync(other, Page, "/Appointments/Complete", IdForm(id));

        Assert.IsTrue(IsAccessDenied(byClient));
        Assert.IsTrue(IsAccessDenied(byOther));
        Assert.AreEqual(AppointmentStatus.Approved, (await LoadAsync(w.F, id)).Status);
    }

    // ---- Access: other provider, Administrator, anonymous, missing token (BR-02, BR-03, BR-08) ----

    // Reject, Cancel and Update by a Trainer who is not the provider: denied and nothing changes.
    [TestMethod]
    [DataRow("Reject", AppointmentStatus.Pending)]
    [DataRow("Cancel", AppointmentStatus.Approved)]
    [DataRow("Update", AppointmentStatus.Approved)]
    public async Task GivenAnotherProvider_WhenRejectingCancellingOrUpdating_ThenAccessIsDeniedAndNothingChanges(
        string action, AppointmentStatus status)
    {
        using var w = await World.CreateAsync();
        var id = await SeedAsync(w.F, w.Client, w.Provider, Slot(10), Slot(11), status);
        using var other = As(w.F, w.Other, AppRoles.Trainer);
        var form = IdForm(id, "hijack");
        if (action == "Update")
        {
            form.Add(new("date", DateOnly.FromDateTime(Day).ToString("yyyy-MM-dd")));
            form.Add(new("time", "16:00"));
        }

        var response = await FormHelper.PostFormAsync(other, Page, $"/Appointments/{action}", form);

        Assert.IsTrue(IsAccessDenied(response));
        var saved = await LoadAsync(w.F, id);
        Assert.AreEqual(status, saved.Status);
        Assert.AreEqual(Slot(10), saved.StartUtc);
        Assert.IsNull(saved.ProviderNote);
    }

    // An Administrator is denied on the page and on every action (BR-08); an anonymous user goes to login.
    [TestMethod]
    public async Task GivenAdministratorOrAnonymous_WhenUsingAppointments_ThenAdminIsDeniedAndAnonymousGoesToLogin()
    {
        using var w = await World.CreateAsync();
        var admin = await w.F.CreateUserAsync("ui-admin@test.local", "Str0ng!Pass", AppRoles.Administrator);
        var id = await SeedAsync(w.F, w.Client, w.Provider, Slot(10), Slot(11), AppointmentStatus.Pending);
        string[] actions = ["Create", "Approve", "Reject", "Complete", "Cancel", "Update"];

        using var adminHttp = As(w.F, admin, AppRoles.Administrator);
        Assert.IsTrue(IsAccessDenied(await adminHttp.GetAsync(Page)));
        foreach (var action in actions)
            Assert.IsTrue(IsAccessDenied(await FormHelper.PostFormAsync(adminHttp, "/Manage", $"/Appointments/{action}", IdForm(id))), action);

        using var anon = w.F.CreateTestClient();
        var page = await anon.GetAsync(Page);
        Assert.AreEqual("/Account/Login", page.Headers.Location!.AbsolutePath);
        foreach (var action in actions)
        {
            var response = await FormHelper.PostFormAsync(anon, "/Account/Login", $"/Appointments/{action}", IdForm(id));
            Assert.AreEqual("/Account/Login", response.Headers.Location!.AbsolutePath, action);
        }
        Assert.AreEqual(AppointmentStatus.Pending, (await LoadAsync(w.F, id)).Status);
    }

    // A state-changing POST without the anti-forgery token is rejected and changes nothing.
    [TestMethod]
    [DataRow("Approve")]
    [DataRow("Reject")]
    [DataRow("Complete")]
    public async Task GivenNoAntiforgeryToken_WhenTrainerPosts_ThenItIsRejectedAndNothingChanges(string action)
    {
        using var w = await World.CreateAsync();
        var id = await SeedStartedAsync(w.F, w.Client, w.Provider, 10, AppointmentStatus.Pending);
        using var trainer = w.AsProvider();

        var response = await FormHelper.PostFormAsync(trainer, Page, $"/Appointments/{action}", IdForm(id), withToken: false);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual(AppointmentStatus.Pending, (await LoadAsync(w.F, id)).Status);
    }

    // ---- Update of a Pending request ----

    [TestMethod]
    public async Task GivenPendingAndApproved_WhenTrainerOpensThePage_ThenBothHaveAnUpdateButtonAndDialog()
    {
        using var w = await World.CreateAsync();
        var pending = await SeedAsync(w.F, w.Client, w.Provider, Slot(9), Slot(10), AppointmentStatus.Pending);
        var approved = await SeedAsync(w.F, w.Client, w.Provider, Slot(14), Slot(15), AppointmentStatus.Approved);
        using var trainer = w.AsProvider();

        var html = await GetPageAsync(trainer);

        foreach (var id in new[] { pending, approved })
        {
            StringAssert.Contains(html, $"data-dialog-open=\"update-dialog-{id}\"");
            StringAssert.Contains(html, $"<dialog id=\"update-dialog-{id}\"");
        }
    }

    [TestMethod]
    public async Task GivenPendingRequest_WhenTrainerUpdatesIt_ThenItMovesStaysPendingAndClientIsNotifiedAndAudited()
    {
        using var w = await World.CreateAsync();
        var id = await SeedAsync(w.F, w.Client, w.Provider, Slot(9), Slot(10), AppointmentStatus.Pending);
        using var trainer = w.AsProvider();
        var form = IdForm(id, "Moved to the afternoon");
        form.Add(new("date", DateOnly.FromDateTime(Day).ToString("yyyy-MM-dd")));
        form.Add(new("time", "14:00"));

        var response = await FormHelper.PostFormAsync(trainer, Page, "/Appointments/Update", form);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var saved = await LoadAsync(w.F, id);
        Assert.AreEqual(AppointmentStatus.Pending, saved.Status);
        Assert.AreEqual(Slot(14), saved.StartUtc);
        Assert.AreEqual("Moved to the afternoon", saved.ProviderNote);
        using var scope = w.F.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.IsTrue(await db.Notifications.AnyAsync(n => n.UserId == w.Client && n.RelatedId == id));
        Assert.IsTrue(await db.AuditLogs.AnyAsync(a => a.UserId == w.Provider && a.Action == "AppointmentUpdated" && a.Detail == $"Appointment {id}"));
    }

    // Current rule: no overlap check when a Pending request is moved; the overlap is checked when it is approved.
    [TestMethod]
    public async Task GivenPendingMovedOntoAnApprovedSlot_WhenApproved_ThenItIsRefusedWithTheConflictBanner()
    {
        using var w = await World.CreateAsync();
        await SeedAsync(w.F, w.Client, w.Provider, Slot(10), Slot(11), AppointmentStatus.Approved);
        var id = await SeedAsync(w.F, w.Client, w.Provider, Slot(14), Slot(15), AppointmentStatus.Pending);
        using var trainer = w.AsProvider();
        var form = IdForm(id);
        form.Add(new("date", DateOnly.FromDateTime(Day).ToString("yyyy-MM-dd")));
        form.Add(new("time", "10:30"));

        var moved = await FormHelper.PostFormAsync(trainer, Page, "/Appointments/Update", form);
        Assert.AreEqual(HttpStatusCode.Redirect, moved.StatusCode);
        Assert.AreEqual(Slot(10, 30), (await LoadAsync(w.F, id)).StartUtc);

        var approve = await FormHelper.PostFormAsync(trainer, Page, "/Appointments/Approve", IdForm(id));

        var html = await Follow(trainer, approve);
        StringAssert.Contains(html, "Appointment not changed");
        StringAssert.Contains(html, "Time conflict");
        Assert.AreEqual(AppointmentStatus.Pending, (await LoadAsync(w.F, id)).Status);
    }

    // ---- 5. Trainer page HTML ----

    [TestMethod]
    public async Task GivenTrainerPage_WhenRendered_ThenBadgesCompleteFormsAndSharedDialogsAreThere()
    {
        using var w = await World.CreateAsync();
        var pending = await SeedAsync(w.F, w.Client, w.Provider, Slot(9), Slot(10), AppointmentStatus.Pending);
        var started = await SeedStartedAsync(w.F, w.Client, w.Provider, 10, AppointmentStatus.Approved);
        var ended = await SeedStartedAsync(w.F, w.Client, w.Provider, 2 * 1440, AppointmentStatus.Approved);
        var future = await SeedAsync(w.F, w.Client, w.Provider, Slot(14), Slot(15), AppointmentStatus.Approved);
        using var trainer = w.AsProvider();

        var html = await GetPageAsync(trainer);

        StringAssert.Contains(html, "pill pill-warning");   // the Pending row
        StringAssert.Contains(html, "pill pill-success");   // the Approved cards

        // "Mark completed" for the started and the ended Approved appointment only.
        var ids = Regex.Matches(html, "<form[^>]*action=\"/Appointments/Complete\"[^>]*>.*?</form>", RegexOptions.Singleline)
            .Select(m => Regex.Match(m.Value, "name=\"id\" value=\"(\\d+)\"").Groups[1].Value).ToList();
        CollectionAssert.AreEquivalent(new[] { started.ToString(), ended.ToString() }, ids);
        Assert.IsFalse(ids.Contains(future.ToString()) || ids.Contains(pending.ToString()));
        StringAssert.Contains(html, "Mark completed");

        // One shared dialog each, with an optional note (max 500) and a confirmation sentence.
        var reject = Dialog(html, "reject-dialog");
        var cancel = Dialog(html, "provider-cancel-dialog");
        foreach (var dialog in new[] { reject, cancel })
        {
            Assert.IsTrue(Regex.IsMatch(dialog, "<textarea[^>]*name=\"note\"[^>]*maxlength=\"500\"|<textarea[^>]*maxlength=\"500\"[^>]*name=\"note\""));
            StringAssert.Contains(dialog, "The client will be notified.");
        }
        StringAssert.Contains(cancel, "This cannot be undone.");
        StringAssert.Contains(reject, "action=\"/Appointments/Reject\"");
        StringAssert.Contains(cancel, "action=\"/Appointments/Cancel\"");

        // The buttons open the dialogs; no other form posts Reject or Cancel directly.
        StringAssert.Contains(html, "data-dialog-open=\"reject-dialog\"");
        StringAssert.Contains(html, "data-dialog-open=\"provider-cancel-dialog\"");
        StringAssert.Contains(html, $"data-reject-id=\"{pending}\"");
        StringAssert.Contains(html, $"data-provider-cancel-id=\"{started}\"");
        Assert.HasCount(1, Regex.Matches(html, "action=\"/Appointments/Reject\""));
        Assert.HasCount(1, Regex.Matches(html, "action=\"/Appointments/Cancel\""));

        // Page rules that already existed.
        StringAssert.Contains(html, "Pending requests");
        StringAssert.Contains(html, "/Appointments/Approve");
        Assert.DoesNotContain("Upcoming", html);
    }

    // ---- 6. Client page HTML ----

    [TestMethod]
    public async Task GivenEveryStatus_WhenClientOpensThePage_ThenEachHasItsSharedBadge()
    {
        using var w = await World.CreateAsync();
        await SeedAsync(w.F, w.Client, w.Provider, Slot(9), Slot(10), AppointmentStatus.Pending);
        await SeedAsync(w.F, w.Client, w.Provider, Slot(11), Slot(12), AppointmentStatus.Approved);
        await SeedAsync(w.F, w.Client, w.Provider, Slot(13), Slot(14), AppointmentStatus.Rejected);
        await SeedAsync(w.F, w.Client, w.Provider, Slot(15), Slot(16), AppointmentStatus.Cancelled);
        await SeedStartedAsync(w.F, w.Client, w.Provider, 1440, AppointmentStatus.Completed);
        using var client = w.AsClient();

        var html = await GetPageAsync(client);

        foreach (var (css, text) in new[]
                 { ("pill-warning", "Pending"), ("pill-success", "Approved"), ("pill-danger", "Rejected"),
                   ("pill-muted", "Cancelled"), ("pill-info", "Completed") })
            Assert.IsTrue(Regex.IsMatch(html, $"pill {css}\"[^>]*>\\s*{text}\\s*<"), $"{text} should use {css}");

        StringAssert.Contains(html, "Upcoming");
        StringAssert.Contains(html, "Past");
        StringAssert.Contains(html, "Cancel this appointment?");
        Assert.DoesNotContain("Pending requests", html);
    }

    [TestMethod]
    public async Task GivenProviderNotes_WhenClientOpensThePage_ThenNotesShowHtmlEncoded()
    {
        using var w = await World.CreateAsync();
        await SeedAsync(w.F, w.Client, w.Provider, Slot(9), Slot(10), AppointmentStatus.Approved, "Bring water");
        await SeedAsync(w.F, w.Client, w.Provider, Slot(11), Slot(12), AppointmentStatus.Rejected, "<b>x</b>");
        using var client = w.AsClient();

        var html = await GetPageAsync(client);

        StringAssert.Contains(html, "Bring water");
        StringAssert.Contains(html, "&lt;b&gt;x&lt;/b&gt;");
        Assert.DoesNotContain("<b>x</b>", html);
    }

    // ---- 7. Request form (dialog and full page) ----

    [TestMethod]
    [DataRow("/Appointments")]
    [DataRow("/Appointments/Create")]
    public async Task GivenRequestForm_WhenRendered_ThenItHasValidationAttributesSpansAndTheSameFieldNames(string url)
    {
        using var w = await World.CreateAsync();
        using var client = w.AsClient();

        var html = await client.GetStringAsync(url);

        foreach (var field in new[] { "ProviderId", "Date", "Time", "Reason" })
        {
            var tag = Regex.Match(html, $"<(?:select|input|textarea)\\b[^>]*\\bname=\"{field}\"[^>]*>").Value;
            StringAssert.Contains(tag, "data-val=\"true\"", field);
            StringAssert.Contains(tag, "data-val-required", field);
            StringAssert.Contains(html, $"data-valmsg-for=\"{field}\"", field);
        }
        StringAssert.Contains(html, "name=\"DurationMinutes\"");
        StringAssert.Contains(html, "name=\"__RequestVerificationToken\"");
    }
}
