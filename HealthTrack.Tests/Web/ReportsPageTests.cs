using System.Net;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Tests.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Web;

/// <summary>Reports pages: role matrix (BR-08), trainer scoping (BR-03), period validation and plain page content. Today is 2026-11-04.</summary>
[TestClass]
[TestCategory("Database")]
public sealed partial class ReportsPageTests
{
    private const string Password = "Str0ng!Pass";
    private static readonly DateOnly Today = new(2026, 11, 4);

    private sealed record World(HealthTrackFactory Factory, string TrainerA, string TrainerB, string Admin, string Alice, string Bruno);

    private static async Task<string> UserAsync(HealthTrackFactory f, string email, string role, string fullName, string? trainerId = null)
    {
        var id = await f.CreateUserAsync(email, Password, role);
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.FullName, fullName).SetProperty(u => u.TrainerId, trainerId));
        return id;
    }

    // Trainer A has Alice Anderson and Zoe Zimmer, Trainer B has Bruno Brown.
    private static async Task<World> CreateWorldAsync()
    {
        var f = new HealthTrackFactory { Clock = new FixedTimeProvider(new DateTimeOffset(Today.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero)) };
        var a = await UserAsync(f, "ta@test.local", AppRoles.Trainer, "Tessa Trainer");
        var b = await UserAsync(f, "tb@test.local", AppRoles.Trainer, "Tomas Trainer");
        var admin = await UserAsync(f, "adm@test.local", AppRoles.Administrator, "Ada Admin");
        var alice = await UserAsync(f, "alice@test.local", AppRoles.Client, "Alice Anderson", a);
        await UserAsync(f, "zoe@test.local", AppRoles.Client, "Zoe Zimmer", a);
        var bruno = await UserAsync(f, "bruno@test.local", AppRoles.Client, "Bruno Brown", b);

        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var logA = ValidWorkoutLog(); logA.ClientId = alice; logA.ExerciseName = "Squat"; logA.LogDate = new DateOnly(2026, 11, 2); logA.NotesEnc = "SECRETNOTE";
        var logB = ValidWorkoutLog(); logB.ClientId = bruno; logB.ExerciseName = "Deadlift"; logB.LogDate = new DateOnly(2026, 11, 2);
        db.WorkoutLogs.AddRange(logA, logB);
        await db.SaveChangesAsync();
        return new World(f, a, b, admin, alice, bruno);
    }

    private static HttpClient As(HealthTrackFactory f, string? role, string? userId = null)
    {
        var http = f.CreateTestClient(role);
        if (userId is not null)
        {
            http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        }

        return http;
    }

    [TestMethod]
    public async Task Index_RedirectsTrainerToPerformanceAndAdministratorToRoutines()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;

        var trainer = await As(w.Factory, AppRoles.Trainer, w.TrainerA).GetAsync("/Reports");
        var admin = await As(w.Factory, AppRoles.Administrator, w.Admin).GetAsync("/Reports");

        Assert.AreEqual(HttpStatusCode.Redirect, trainer.StatusCode);
        Assert.AreEqual("/Reports/Performance", trainer.Headers.Location!.OriginalString);
        Assert.AreEqual(HttpStatusCode.Redirect, admin.StatusCode);
        Assert.AreEqual("/Reports/Routines", admin.Headers.Location!.OriginalString);
    }

    // path, then expected for Anonymous, Client, Trainer, Administrator ("200", "login", "denied").
    [TestMethod]
    [DataRow("/Reports/Performance", "login", "denied", "200", "denied")]
    [DataRow("/Reports/Routines", "login", "denied", "200", "200")]
    [DataRow("/Reports/Engagement", "login", "denied", "denied", "200")]
    [DataRow("/Reports/ExportCsv", "login", "denied", "200", "denied")]
    [DataRow("/Reports", "login", "denied", "302", "302")]
    public async Task RoleMatrix_EveryReportUrl(string path, string anonymous, string client, string trainer, string admin)
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        var cases = new (string Who, HttpClient Http, string Expected)[]
        {
            ("Anonymous", As(w.Factory, null), anonymous),
            ("Client", As(w.Factory, AppRoles.Client, w.Alice), client),
            ("Trainer", As(w.Factory, AppRoles.Trainer, w.TrainerA), trainer),
            ("Administrator", As(w.Factory, AppRoles.Administrator, w.Admin), admin)
        };

        foreach (var (who, http, expected) in cases)
        {
            using (http)
            {
                var response = await http.GetAsync(path);
                switch (expected)
                {
                    case "200":
                        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, $"{who} on {path}");
                        break;
                    case "302":
                        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, $"{who} on {path}");
                        break;
                    case "login":
                        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, $"{who} on {path}");
                        Assert.AreEqual("/Account/Login", response.Headers.Location!.AbsolutePath, $"{who} on {path}");
                        break;
                    default:
                        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode, $"{who} on {path}");
                        Assert.AreEqual("/Error/AccessDenied", response.Headers.Location!.AbsolutePath, $"{who} on {path}");
                        Assert.AreEqual(HttpStatusCode.Forbidden, (await http.GetAsync(response.Headers.Location)).StatusCode, $"{who} on {path}");
                        break;
                }
            }
        }
    }

    [TestMethod]
    public async Task Performance_ListsOnlyTheSignedInTrainersClients()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Trainer, w.TrainerA);

        var html = await (await http.GetAsync("/Reports/Performance")).Content.ReadAsStringAsync();

        Assert.Contains("Client performance", html);
        Assert.Contains("Alice Anderson", html);
        Assert.Contains("Zoe Zimmer", html);
        Assert.DoesNotContain("Bruno Brown", html);
    }

    [TestMethod]
    public async Task AdministratorReports_ShowAggregatesOnly()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Administrator, w.Admin);

        var routines = await (await http.GetAsync("/Reports/Routines")).Content.ReadAsStringAsync();
        var engagement = await (await http.GetAsync("/Reports/Engagement")).Content.ReadAsStringAsync();

        Assert.Contains("Squat", routines);
        Assert.Contains("Deadlift", routines);
        Assert.Contains("Tessa Trainer", engagement);
        Assert.Contains("Tomas Trainer", engagement);
        foreach (var page in new[] { routines, engagement })
        {
            Assert.DoesNotContain("Alice Anderson", page);
            Assert.DoesNotContain("Bruno Brown", page);
            Assert.DoesNotContain("SECRETNOTE", page);
        }
    }

    [TestMethod]
    [DataRow("/Reports/Performance?from=abc")]
    [DataRow("/Reports/Performance?from=2026-02-01&to=2026-01-01")]
    [DataRow("/Reports/Performance?from=2025-01-01&to=2026-02-05")]
    [DataRow("/Reports/Routines?to=notadate")]
    public async Task InvalidPeriod_Gives400WithAMessage_NotAnExceptionPage(string url)
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Trainer, w.TrainerA);

        var response = await http.GetAsync(url);
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("alert-danger", html);
        Assert.DoesNotContain("Something went wrong", html);
        Assert.DoesNotContain("Alice Anderson", html);
    }

    [TestMethod]
    public async Task ExportCsv_InvalidPeriod_Gives400()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Trainer, w.TrainerA);

        Assert.AreEqual(HttpStatusCode.BadRequest, (await http.GetAsync("/Reports/ExportCsv?from=2026-02-01&to=2026-01-01")).StatusCode);
    }

    [TestMethod]
    public async Task ValidPeriod_IsKeptInTheFilterInputs()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Trainer, w.TrainerA);

        var html = await (await http.GetAsync("/Reports/Performance?from=2026-10-01&to=2026-10-31")).Content.ReadAsStringAsync();

        Assert.Contains("name=\"from\" value=\"2026-10-01\"", html);
        Assert.Contains("name=\"to\" value=\"2026-10-31\"", html);
    }

    [GeneratedRegex("(?:src|href)\\s*=\\s*[\"']https?://", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalReference();

    [TestMethod]
    public async Task ReportPages_AreFreeOfCiteFragmentsExternalHostsAndBootstrap4Classes()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        var removed = new[] { "font-weight-bold", "thead-light", "text-left", "badge-", "form-inline", "mr-2", "ml-2", "container-fluid mt-4" };

        foreach (var (role, id, path) in new[]
                 {
                     (AppRoles.Trainer, w.TrainerA, "/Reports/Performance"), (AppRoles.Trainer, w.TrainerA, "/Reports/Routines"),
                     (AppRoles.Administrator, w.Admin, "/Reports/Engagement")
                 })
        {
            using var http = As(w.Factory, role, id);
            var html = await (await http.GetAsync(path)).Content.ReadAsStringAsync();

            Assert.DoesNotContain("[cite", html, path);
            Assert.IsFalse(ExternalReference().IsMatch(html), $"{path} references an external host");
            foreach (var cls in removed)
            {
                Assert.DoesNotContain(cls, html, $"{path} still uses {cls}");
            }
        }
    }

    [TestMethod]
    public async Task ExportCsv_AsTrainer_ReturnsHeaderAndOneRowPerAssignedClient()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Trainer, w.TrainerA);

        var response = await http.GetAsync("/Reports/ExportCsv");
        var lines = (await response.Content.ReadAsStringAsync()).Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.HasCount(3, lines);
        Assert.StartsWith("Client,", lines[0]);
        Assert.DoesNotContain("Bruno Brown", string.Join("\n", lines));
    }
}
