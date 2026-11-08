using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>Each SRS 3.2 / 3.3 card is on its dashboard. All three dashboards are live; no sample data is left in the app.</summary>
[TestClass]
public sealed class DashboardCardsTests
{
    // The sample class, its JSON file, its registration and every reference to it are gone.
    [TestMethod]
    public void NoSampleDataIsLeftInTheApp()
    {
        Assert.IsNull(typeof(Program).Assembly.GetTypes().FirstOrDefault(t => t.Name == "DashboardSample"));
        Assert.IsFalse(File.Exists(Path.Combine(SourceScanTests.Root, "Data", "dashboard-sample.json")));

        var sources = Directory.EnumerateFiles(SourceScanTests.Root, "*.*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(SourceScanTests.Root, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("bin/") && !f.StartsWith("obj/") && !f.StartsWith("HealthTrack.Tests/") && !f.StartsWith("docs/")
                        && !f.StartsWith("wwwroot/lib/") && !f.StartsWith(".git/") && !f.StartsWith(".claude/")
                        && (f.EndsWith(".cs") || f.EndsWith(".cshtml") || f.EndsWith(".csproj") || f.EndsWith(".json")));
        var offenders = sources
            .Where(f => File.ReadAllText(Path.Combine(SourceScanTests.Root, f)).Contains("DashboardSample")
                        || File.ReadAllText(Path.Combine(SourceScanTests.Root, f)).Contains("dashboard-sample"))
            .ToList();

        Assert.IsEmpty(offenders, "Sample data is still referenced in: " + string.Join(", ", offenders));
    }

    [TestMethod]
    public void ActivityLabels_MapKnownActions_AndFallBackToTheRawName()
    {
        Assert.AreEqual("Trainer viewed a client", HealthTrack.ViewModels.ActivityLabels.For("TrainerViewedClient"));
        Assert.AreEqual("Signed in", HealthTrack.ViewModels.ActivityLabels.For("Login"));
        Assert.AreEqual("SomethingNew", HealthTrack.ViewModels.ActivityLabels.For("SomethingNew"));
    }

    [TestMethod]
    [TestCategory("Database")]
    public async Task Client_ShowsRequiredCards_AndAtMostFiveAppointments()
    {
        using var factory = new HealthTrackFactory();
        var id = await factory.CreateUserAsync("cards-client@test.local", "Client@12345", AppRoles.Client);
        var trainer = await factory.CreateUserAsync("cards-trainer@test.local", "Trainer@12345", AppRoles.Trainer);
        using (var scope = factory.Services.CreateScope())
        {
            // Seven appointments that have not ended yet: the dashboard must list only the next five (REQ-FUNC-2.4).
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            for (var i = 1; i <= 7; i++)
            {
                var start = DateTime.UtcNow.AddDays(i);
                db.Appointments.Add(new Appointment { ClientId = id, ProviderId = trainer, ReasonEnc = "enc", Status = AppointmentStatus.Approved, StartUtc = start, EndUtc = start.AddHours(1) });
            }

            await db.SaveChangesAsync();
        }

        using var client = factory.CreateTestClient(AppRoles.Client);
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, id);

        var response = await client.GetAsync("/Dashboard/Client");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        foreach (var label in new[] { "Current weight", "BMI", "Calories burned (7 days)", "Calories today", "Today's plan",
                                      "Upcoming appointments", "Notifications", "Latest trainer feedback", "Weight, last 30 days" })
        {
            StringAssert.Contains(html, label);
        }
        Assert.AreEqual(5, html.Split("class=\"appt-item\"").Length - 1, "REQ-FUNC-2.4: the next 5 appointments only.");
    }

    [TestMethod]
    [TestCategory("Database")]
    public async Task Trainer_ShowsRequiredCards()
    {
        using var factory = new HealthTrackFactory();
        var trainer = await factory.CreateUserAsync("cards-t2@test.local", "Trainer@12345", AppRoles.Trainer);
        var assigned = await factory.CreateUserAsync("cards-c2@test.local", "Client@12345", AppRoles.Client);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Users.Single(u => u.Id == assigned).TrainerId = trainer;
            db.Appointments.Add(new Appointment
            {
                ClientId = assigned, ProviderId = trainer, ReasonEnc = "enc", Status = AppointmentStatus.Pending,
                StartUtc = DateTime.UtcNow.AddDays(2), EndUtc = DateTime.UtcNow.AddDays(2).AddHours(1)
            });
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateTestClient(AppRoles.Trainer);
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, trainer);

        var response = await client.GetAsync("/Dashboard/Trainer");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        foreach (var label in new[] { "Assigned clients", "Weight / BMI", "Adherence", "Last log", "New workout plan for", "New diet plan for",
                                      "Pending appointment requests", "Needs attention", "Adherence breakdown", "Shortcuts" })
        {
            StringAssert.Contains(html, label);
        }
    }
}
