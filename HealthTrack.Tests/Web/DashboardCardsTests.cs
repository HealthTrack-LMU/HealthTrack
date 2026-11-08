using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;

namespace HealthTrack.Tests.Web;

/// <summary>Each SRS 3.2 / 3.3 card is on its dashboard, and the sample-data file loads (UI-only phase).</summary>
[TestClass]
public sealed class DashboardCardsTests
{
    [TestMethod]
    public void SampleDataFile_LoadsTheClientAndTrainerSections()
    {
        var sample = DashboardSample.Load(SourceScanTests.Root);

        Assert.IsNotEmpty(sample.Client.Appointments);
        Assert.IsNotEmpty(sample.Trainer.Clients);
    }

    // The Administrator dashboard is live now: the sample file must not carry an admin section any more.
    [TestMethod]
    public void SampleDataFile_HasNoAdminSection()
    {
        var json = File.ReadAllText(Path.Combine(SourceScanTests.Root, "Data", "dashboard-sample.json"));

        Assert.DoesNotContain("\"admin\"", json);
        Assert.IsNull(typeof(DashboardSample).GetProperty("Admin"));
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
        using var client = factory.CreateTestClient(AppRoles.Client);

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
