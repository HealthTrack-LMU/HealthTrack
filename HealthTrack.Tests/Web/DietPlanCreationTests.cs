using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-5.2, Gherkin:
//   Given a Trainer enters a DailyCalorieTarget of 100
//   When the form is submitted
//   Then a validation error is shown and no plan is saved
[TestClass]
[TestCategory("Database")]
public sealed class DietPlanCreationTests
{
    // Builds the form fields a Trainer would post, with the calorie target we want to test.
    private static List<KeyValuePair<string, string>> DietForm(string clientId, string calorieTarget) =>
    [
        new("ClientId", clientId), new("Title", "Cut"), new("DailyCalorieTarget", calorieTarget),
        new("StartDate", "2026-11-01"), new("EndDate", "2026-11-28"),
        new("Items[0].MealType", "Breakfast"), new("Items[0].Description", "Oats"), new("Items[0].Calories", "300")
    ];

    // Targets outside 500 to 6000 must be rejected: the form is shown again and nothing is saved.
    [TestMethod]
    [DataRow("100")]
    [DataRow("499")]
    [DataRow("6001")]
    public async Task GivenCalorieTargetOutOfRange_WhenTrainerSubmits_ThenValidationErrorAndNoPlanSaved(string target)
    {
        using var factory = new HealthTrackFactory();
        using var http = factory.CreateTestClient(AppRoles.Trainer);

        var response = await FormHelper.PostFormAsync(http, "/DietPlans/Create", "/DietPlans/Create", DietForm(string.Empty, target));

        // The page is shown again (200) with an error on the calorie field.
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "DailyCalorieTarget"));

        // No diet plan was written to the database.
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(0, await db.DietPlans.CountAsync(p => p.Title == "Cut"));
    }

    // BR-03: a client who is not assigned to this trainer gets access denied and nothing is saved.
    [TestMethod]
    public async Task GivenUnassignedClient_WhenTrainerSubmitsDietPlan_ThenAccessIsDeniedAndNothingIsSaved()
    {
        using var factory = new HealthTrackFactory();
        var clientId = await factory.CreateUserAsync($"c-{Guid.NewGuid():N}@test.local", "Passw0rd!x", AppRoles.Client);
        using var http = factory.CreateTestClient(AppRoles.Trainer);

        var response = await FormHelper.PostFormAsync(http, "/DietPlans/Create", "/DietPlans/Create", DietForm(clientId, "2000"));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/Error/AccessDenied", response.Headers.Location!.AbsolutePath);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(0, await db.DietPlans.CountAsync(p => p.ClientId == clientId));
    }
}