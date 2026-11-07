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
        db.AuditLogs.Add(new AuditLog { UserId = alice, Action = "Login", CreatedAt = new DateTime(2026, 11, 3, 8, 0, 0, DateTimeKind.Utc) });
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
    [DataRow("/Reports/ExportPerformanceCsv", "login", "denied", "200", "denied")]
    [DataRow("/Reports/ExportRoutinesCsv", "login", "denied", "200", "200")]
    [DataRow("/Reports/ExportEngagementCsv", "login", "denied", "denied", "200")]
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
    public async Task ExportPerformanceCsv_InvalidPeriod_Gives400()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Trainer, w.TrainerA);

        Assert.AreEqual(HttpStatusCode.BadRequest, (await http.GetAsync("/Reports/ExportPerformanceCsv?from=2026-02-01&to=2026-01-01")).StatusCode);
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
                     (AppRoles.Administrator, w.Admin, "/Reports/Engagement"), (AppRoles.Administrator, w.Admin, "/Reports/Routines")
                 })
        {
            using var http = As(w.Factory, role, id);
            var html = await (await http.GetAsync(path)).Content.ReadAsStringAsync();

            Assert.DoesNotContain("[cite", html, path);
            if (path != "/Reports/Performance")
            {
                Assert.Contains("/lib/chartjs/dist/chart.umd.js", html, path);
                Assert.Contains("/js/reports.js", html, path);
            }
            Assert.IsFalse(ExternalReference().IsMatch(html), $"{path} references an external host");
            foreach (var cls in removed)
            {
                Assert.DoesNotContain(cls, html, $"{path} still uses {cls}");
            }
        }
    }

    [TestMethod]
    public async Task ExportPerformanceCsv_AsTrainer_ReturnsHeaderAndOneRowPerAssignedClient()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Trainer, w.TrainerA);

        var response = await http.GetAsync("/Reports/ExportPerformanceCsv");
        var lines = CsvTestParser.Parse(await response.Content.ReadAsByteArrayAsync()).Select(r => string.Join(",", r)).ToArray();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.HasCount(3, lines);
        Assert.StartsWith("Client,", lines[0]);
        Assert.StartsWith("ClientPerformance_", response.Content.Headers.ContentDisposition!.FileName!);
        Assert.DoesNotContain("Bruno Brown", string.Join("\n", lines));
    }

    // ---------- Exports (S5, S6) ----------

    [TestMethod]
    [DataRow("/Reports/ExportPerformanceCsv", AppRoles.Trainer, "ClientPerformance_", 3, true)]
    [DataRow("/Reports/ExportRoutinesCsv", AppRoles.Trainer, "PopularRoutines_", 2, true)]
    [DataRow("/Reports/ExportRoutinesCsv", AppRoles.Administrator, "PopularRoutines_", 3, false)]
    [DataRow("/Reports/ExportEngagementCsv", AppRoles.Administrator, "Engagement_", 6, false)]
    public async Task Exports_ReturnCsvThatParsesToTheExpectedRecords(string path, string role, string namePrefix, int records, bool exact)
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, role, role == AppRoles.Trainer ? w.TrainerA : w.Admin);

        var response = await http.GetAsync($"{path}?from=2026-10-26&to=2026-11-04");
        var csv = CsvTestParser.Parse(await response.Content.ReadAsByteArrayAsync());

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.AreEqual($"{namePrefix}20261026_20261104.csv", response.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        // Administrator totals also include the seeded demo data, so those rows only set a minimum.
        var listing = string.Join(" | ", csv.Select(r => string.Join(",", r)));
        if (exact)
        {
            Assert.HasCount(records, csv, listing);
        }
        else
        {
            Assert.IsGreaterThanOrEqualTo(records, csv.Count, listing);
        }
    }

    [TestMethod]
    public async Task Exports_WithNoData_StillReturnTheHeaderRow()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Administrator, w.Admin);

        var response = await http.GetAsync("/Reports/ExportRoutinesCsv?from=2025-01-01&to=2025-01-31");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.HasCount(1, CsvTestParser.Parse(await response.Content.ReadAsByteArrayAsync()));
    }

    [TestMethod]
    [DataRow("/Reports/ExportPerformanceCsv", AppRoles.Trainer)]
    [DataRow("/Reports/ExportRoutinesCsv", AppRoles.Trainer)]
    [DataRow("/Reports/ExportEngagementCsv", AppRoles.Administrator)]
    public async Task Exports_InvalidPeriods_Give400NotAnError(string path, string role)
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, role, role == AppRoles.Trainer ? w.TrainerA : w.Admin);

        foreach (var query in new[] { "from=2026-02-01&to=2026-01-01", "from=2025-01-01&to=2026-02-05", "from=abc" })
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, (await http.GetAsync($"{path}?{query}")).StatusCode, query);
        }
    }

    // S7: REQ-FUNC-7.7, every report action filters by a period.
    [TestMethod]
    public void EveryReportAction_ExceptIndex_AcceptsFromAndToAsNullableDates()
    {
        var actions = typeof(HealthTrack.Controllers.ReportsController)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(m => m.Name != "Index" && !m.IsSpecialName).ToList();

        Assert.IsGreaterThanOrEqualTo(6, actions.Count);
        foreach (var action in actions)
        {
            var parameters = action.GetParameters();
            Assert.IsTrue(parameters.Any(p => p.Name == "from" && p.ParameterType == typeof(DateOnly?)), $"{action.Name} needs from");
            Assert.IsTrue(parameters.Any(p => p.Name == "to" && p.ParameterType == typeof(DateOnly?)), $"{action.Name} needs to");
        }
    }

    // ---------- Empty states and charts (B3, C6) ----------

    private static async Task<string> GetHtml(HttpClient http, string url) => await (await http.GetAsync(url)).Content.ReadAsStringAsync();

    [TestMethod]
    public async Task Performance_TrainerWithoutClients_ShowsMessageAndNoExportLink()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        var lonely = await UserAsync(w.Factory, "lonely@test.local", AppRoles.Trainer, "Lonely Trainer");
        using var http = As(w.Factory, AppRoles.Trainer, lonely);

        var html = await GetHtml(http, "/Reports/Performance");

        Assert.Contains("No clients are assigned to you yet.", html);
        Assert.DoesNotContain("ExportPerformanceCsv", html);
    }

    [TestMethod]
    public async Task Performance_ClientWithoutActivity_ShowsMessageButKeepsTheTable()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        var trainer = await UserAsync(w.Factory, "quiet@test.local", AppRoles.Trainer, "Quiet Trainer");
        await UserAsync(w.Factory, "idle@test.local", AppRoles.Client, "Idle Client", trainer);
        using var http = As(w.Factory, AppRoles.Trainer, trainer);

        var html = await GetHtml(http, "/Reports/Performance");

        Assert.Contains("No workouts, measurements or plans were recorded for your clients in this period.", html);
        Assert.Contains("Idle Client", html);
    }

    [TestMethod]
    public async Task Performance_RejectedPeriod_ShowsOnlyTheError()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Trainer, w.TrainerA);

        var html = await GetHtml(http, "/Reports/Performance?from=2026-02-01&to=2026-01-01");

        Assert.Contains("alert-danger", html);
        Assert.DoesNotContain("ExportPerformanceCsv", html);
        Assert.DoesNotContain("data-chart", html);
    }

    [TestMethod]
    public async Task AdministratorPages_WithNoActivity_ShowMessagesNoChartAndNoExportLink()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Administrator, w.Admin);

        var routines = await GetHtml(http, "/Reports/Routines?from=2025-01-01&to=2025-01-31");
        var engagement = await GetHtml(http, "/Reports/Engagement?from=2025-01-01&to=2025-01-31");

        Assert.Contains("No workouts or plans were recorded in this period.", routines);
        Assert.Contains("No activity was recorded in this period.", engagement);
        Assert.DoesNotContain("data-chart", routines);
        Assert.DoesNotContain("data-chart", engagement);
        Assert.DoesNotContain("ExportRoutinesCsv", routines);
        Assert.DoesNotContain("ExportEngagementCsv", engagement);
    }

    [TestMethod]
    public async Task AdministratorPages_WithActivity_ShowChartsAndNoEmptyMessage()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Administrator, w.Admin);

        var routines = await GetHtml(http, "/Reports/Routines");
        var engagement = await GetHtml(http, "/Reports/Engagement");

        Assert.Contains("data-chart", routines);
        Assert.Contains("data-chart", engagement);
        Assert.DoesNotContain("were recorded in this period", routines);
        Assert.DoesNotContain("No activity was recorded", engagement);
        Assert.Contains("ExportRoutinesCsv", routines);
        Assert.Contains("ExportEngagementCsv", engagement);
    }

    // C3: the chart data travels in an HTML-encoded attribute and must decode to valid JSON.
    [TestMethod]
    public async Task ChartAttributes_DecodeToJsonWithTheReportFigures()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        using var http = As(w.Factory, AppRoles.Administrator, w.Admin);

        var routines = await GetHtml(http, "/Reports/Routines");
        var engagement = await GetHtml(http, "/Reports/Engagement");

        var routinesJson = System.Text.Json.JsonDocument.Parse(System.Net.WebUtility.HtmlDecode(Regex.Match(routines, "data-chart=\"([^\"]*)\"").Groups[1].Value));
        Assert.IsTrue(routinesJson.RootElement.GetProperty("labels").EnumerateArray().Any(l => l.GetString() == "Squat"));
        var weekly = System.Text.Json.JsonDocument.Parse(System.Net.WebUtility.HtmlDecode(
            Regex.Match(engagement, "data-kind=\"engagement-weekly\" data-chart=\"([^\"]*)\"").Groups[1].Value));
        Assert.AreEqual(weekly.RootElement.GetProperty("labels").GetArrayLength(), weekly.RootElement.GetProperty("activeUsers").GetArrayLength());
        Assert.DoesNotContain("<script>", routines.Replace("<script src", ""), "No inline script blocks.");
    }

    // H3: REQ-NF-SEC-3.3, report pages never read an encrypted column. Uses the EF command log of the test host.
    [TestMethod]
    public async Task ReportPages_NeverSendSqlThatMentionsAnEncryptedColumn()
    {
        var w = await CreateWorldAsync();
        using var _ = w.Factory;
        string[] encrypted = ["NotesEnc", "ReasonEnc", "BloodPressureEnc", "HeartRateEnc", "MessageEnc"];
        using var admin = As(w.Factory, AppRoles.Administrator, w.Admin);
        using var trainer = As(w.Factory, AppRoles.Trainer, w.TrainerA);

        // Only commands sent by the requests below count; the seeder and test setup legitimately write encrypted columns.
        var before = w.Factory.Logs.Entries.Count;
        Assert.AreEqual(HttpStatusCode.OK, (await admin.GetAsync("/Reports/Routines")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await admin.GetAsync("/Reports/Engagement")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await trainer.GetAsync("/Reports/Performance")).StatusCode);

        var commands = w.Factory.Logs.Entries.Skip(before)
            .Where(e => e.Category == "Microsoft.EntityFrameworkCore.Database.Command").Select(e => e.Message).ToList();
        if (commands.Count == 0)
        {
            Assert.Inconclusive("The EF command log category is not enabled in the test host, so the SQL could not be inspected.");
        }

        foreach (var column in encrypted)
        {
            Assert.IsFalse(commands.Any(c => c.Contains(column, StringComparison.Ordinal)), $"A report request read {column}.");
        }
    }
}
