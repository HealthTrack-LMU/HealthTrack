using System.Net;
using HealthTrack.Models;

namespace HealthTrack.Tests.Web;

/// <summary>Admin KPI overview: aggregate counts only (REQ-FUNC-4.1, 4.2, BR-08). UI-only phase: values are placeholders.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AdminDashboardTests
{
    [TestMethod]
    public async Task Admin_ShowsAggregateKpiCards_AndNoIndividualEntries()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(AppRoles.Administrator);

        var response = await client.GetAsync("/Dashboard/Admin");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        foreach (var label in new[] { "Clients", "Trainers", "Administrators", "Active users (7 days)", "Appointments by status", "Logs this week" })
        {
            StringAssert.Contains(html, label);
        }
        Assert.DoesNotContain("<table", html, "BR-08: no individual workout or meal rows on the admin dashboard.");
    }
}
