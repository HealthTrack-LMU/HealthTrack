using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>Each SRS 3.2 / 3.3 card is on its dashboard; only the Trainer dashboard still reads the sample-data file.</summary>
[TestClass]
public sealed class DashboardCardsTests
{
    [TestMethod]
    public void SampleDataFile_LoadsTheTrainerSection()
    {
        var sample = DashboardSample.Load(SourceScanTests.Root);

        Assert.IsNotEmpty(sample.Trainer.Clients);
    }

    // The Administrator and Client dashboards are live now: the sample file must carry neither section any more.
    [TestMethod]
    public void SampleDataFile_HasNoAdminOrClientSection()
    {
        var json = File.ReadAllText(Path.Combine(SourceScanTests.Root, "Data", "dashboard-sample.json"));

        Assert.DoesNotContain("\"admin\"", json);
        Assert.DoesNotContain("\"client\"", json);
        Assert.IsNull(typeof(DashboardSample).GetProperty("Admin"));
        Assert.IsNull(typeof(DashboardSample).GetProperty("Client"));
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
        using var client = factory.CreateTestClient(AppRoles.Trainer);

        var response = await client.GetAsync("/Dashboard/Trainer");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        foreach (var label in new[] { "Assigned clients", "Weight / BMI", "Adherence", "Last log", "New workout plan for", "New diet plan for",
                                      "Pending appointment requests" })
        {
            StringAssert.Contains(html, label);
        }
    }
}
