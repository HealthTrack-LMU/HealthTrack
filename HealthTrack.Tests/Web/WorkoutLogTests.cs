using System.ComponentModel.DataAnnotations;
using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-5.5, Gherkin:
//   Given a Client enters a duration of 0 minutes
//   When the form is submitted
//   Then a validation error is shown and no log is saved
// Also: date not in the future, calories 0 to 5000, notes stored encrypted, and clients only touch their own logs.
[TestClass]
[TestCategory("Database")]
public sealed class WorkoutLogTests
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

    // A valid log to start from. Each test then breaks one field.
    private static WorkoutLogViewModel ValidLog() =>
        new() { ExerciseName = "Run", DurationMinutes = 30, CaloriesBurned = 250 };

    // ---- Validation rules (no database needed) ----

    [TestMethod]
    [DataRow(0)]
    [DataRow(601)]
    public void GivenDurationOutOfRange_WhenSubmitted_ThenItIsRejected(int minutes)
    {
        var log = ValidLog();
        log.DurationMinutes = minutes;

        Assert.IsTrue(HasErrorFor(Validate(log), nameof(WorkoutLogViewModel.DurationMinutes)));
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(5001)]
    public void GivenCaloriesOutOfRange_WhenSubmitted_ThenItIsRejected(int calories)
    {
        var log = ValidLog();
        log.CaloriesBurned = calories;

        Assert.IsTrue(HasErrorFor(Validate(log), nameof(WorkoutLogViewModel.CaloriesBurned)));
    }

    [TestMethod]
    public void GivenFutureDate_WhenSubmitted_ThenItIsRejected()
    {
        var log = ValidLog();
        log.LogDate = DateOnly.FromDateTime(DateTime.Today.AddDays(2));

        Assert.IsTrue(HasErrorFor(Validate(log), nameof(WorkoutLogViewModel.LogDate)));
    }

    [TestMethod]
    public void GivenValidLog_WhenSubmitted_ThenItIsAccepted()
    {
        Assert.IsEmpty(Validate(ValidLog()));
    }

    // ---- Web behaviour (real database) ----

    private static List<KeyValuePair<string, string>> LogForm(string duration, string notes = "") =>
    [
        new("LogDate", DateTime.Today.ToString("yyyy-MM-dd")), new("ExerciseName", "Run"),
        new("DurationMinutes", duration), new("CaloriesBurned", "250"), new("Notes", notes)
    ];

    // Makes an HTTP client that acts as a specific user.
    private static HttpClient As(HealthTrackFactory f, string userId)
    {
        var http = f.CreateTestClient(AppRoles.Client);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    // The Gherkin scenario: duration 0 shows an error and nothing is saved.
    [TestMethod]
    public async Task GivenDurationOf0_WhenClientSubmitsTheForm_ThenErrorIsShownAndNoLogIsSaved()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("wl-c1@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/WorkoutLogs/Create", "/WorkoutLogs/Create", LogForm("0"));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "DurationMinutes"));
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(0, await db.WorkoutLogs.CountAsync(l => l.ClientId == clientId));
    }

    // A valid log is saved for the client and the notes are stored encrypted (NotesEnc), not as plain text.
    [TestMethod]
    public async Task GivenValidLogWithNotes_WhenClientSubmits_ThenItIsSavedWithEncryptedNotes()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("wl-c2@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/WorkoutLogs/Create", "/WorkoutLogs/Create", LogForm("30", "Felt strong today"));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var log = await db.WorkoutLogs.AsNoTracking().SingleAsync(l => l.ClientId == clientId);
        Assert.IsFalse(string.IsNullOrEmpty(log.NotesEnc));
        Assert.IsFalse(log.NotesEnc!.Contains("Felt strong"));
    }

    // Another client can neither open the edit page nor delete someone else's log.
    [TestMethod]
    public async Task GivenAnotherClientsLog_WhenEditedOrDeleted_ThenAccessIsDeniedAndLogStays()
    {
        using var f = new HealthTrackFactory();
        var owner = await f.CreateUserAsync("wl-owner@test.local", "Str0ng!Pass", AppRoles.Client);
        var other = await f.CreateUserAsync("wl-other@test.local", "Str0ng!Pass", AppRoles.Client);
        int logId;
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var log = new WorkoutLog
            {
                ClientId = owner, LogDate = DateOnly.FromDateTime(DateTime.Today),
                ExerciseName = "Run", DurationMinutes = 30, CaloriesBurned = 200
            };
            db.WorkoutLogs.Add(log);
            await db.SaveChangesAsync();
            logId = log.Id;
        }
        using var http = As(f, other);

        var edit = await http.GetAsync($"/WorkoutLogs/Edit/{logId}");
        var delete = await FormHelper.PostFormAsync(http, "/WorkoutLogs/Create", $"/WorkoutLogs/Delete/{logId}", []);

        Assert.AreEqual("/Error/AccessDenied", edit.Headers.Location!.AbsolutePath);
        Assert.AreEqual("/Error/AccessDenied", delete.Headers.Location!.AbsolutePath);
        using var check = f.Services.CreateScope();
        var checkDb = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.IsTrue(await checkDb.WorkoutLogs.AnyAsync(l => l.Id == logId));
    }
}