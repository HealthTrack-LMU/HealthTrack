using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-5.3 and 5.4, Gherkin:
//   Given a Trainer archives an active plan
//   When the Client opens the plans page
//   Then the plan appears under past plans and not as active
// Also: only the Trainer who owns a plan can edit or archive it, and Clients see plans read-only.
[TestClass]
[TestCategory("Database")]
public sealed class PlanOwnershipAndArchiveTests
{
    // Creates a client assigned to a trainer, plus a second trainer who is a stranger.
    private static async Task<(HealthTrackFactory F, string Client, string Trainer, string Stranger)> WorldAsync()
    {
        var f = new HealthTrackFactory();
        var client = await f.CreateUserAsync("pl-c1@test.local", "Str0ng!Pass", AppRoles.Client);
        var trainer = await f.CreateUserAsync("pl-t1@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var stranger = await f.CreateUserAsync("pl-t2@test.local", "Str0ng!Pass", AppRoles.Trainer);

        // Assign the client to the first trainer (BR-03).
        using var scope = f.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users
            .Where(u => u.Id == client).ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, trainer));
        return (f, client, trainer, stranger);
    }

    // Saves an active workout plan owned by the given trainer and returns its id.
    private static async Task<int> AddPlanAsync(HealthTrackFactory f, string trainerId, string clientId, string title)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var plan = new WorkoutPlan
        {
            TrainerId = trainerId, ClientId = clientId, Title = title,
            StartDate = new DateOnly(2026, 11, 1), EndDate = new DateOnly(2026, 11, 28), IsActive = true
        };
        db.WorkoutPlans.Add(plan);
        await db.SaveChangesAsync();
        return plan.Id;
    }

    // Reads the plan again from the database to check its current state.
    private static async Task<WorkoutPlan> LoadPlanAsync(HealthTrackFactory f, int id)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.WorkoutPlans.AsNoTracking().SingleAsync(p => p.Id == id);
    }

    // Makes an HTTP client that acts as a specific user.
    private static HttpClient As(HealthTrackFactory f, string role, string userId)
    {
        var http = f.CreateTestClient(role);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    private static readonly List<KeyValuePair<string, string>> NoFields = [];

    // The owner trainer can archive. The plan is kept (history) but is no longer active.
    [TestMethod]
    public async Task GivenOwnerTrainer_WhenTheyArchiveAPlan_ThenItIsInactiveButKept()
    {
        var w = await WorldAsync();
        using var _ = w.F;
        var id = await AddPlanAsync(w.F, w.Trainer, w.Client, "Owner plan");
        using var http = As(w.F, AppRoles.Trainer, w.Trainer);

        var response = await FormHelper.PostFormAsync(http, "/WorkoutPlans/Create", $"/WorkoutPlans/Archive/{id}", NoFields);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/WorkoutPlans", response.Headers.Location!.OriginalString);
        Assert.IsFalse((await LoadPlanAsync(w.F, id)).IsActive);
    }

    // Another trainer cannot archive or open the edit page of someone else's plan.
    [TestMethod]
    public async Task GivenAnotherTrainer_WhenTheyArchiveOrEditThePlan_ThenAccessIsDeniedAndPlanIsUnchanged()
    {
        var w = await WorldAsync();
        using var _ = w.F;
        var id = await AddPlanAsync(w.F, w.Trainer, w.Client, "Not yours");
        using var http = As(w.F, AppRoles.Trainer, w.Stranger);

        var archive = await FormHelper.PostFormAsync(http, "/WorkoutPlans/Create", $"/WorkoutPlans/Archive/{id}", NoFields);
        var edit = await http.GetAsync($"/WorkoutPlans/Edit/{id}");

        Assert.AreEqual("/Error/AccessDenied", archive.Headers.Location!.AbsolutePath);
        Assert.AreEqual("/Error/AccessDenied", edit.Headers.Location!.AbsolutePath);
        Assert.IsTrue((await LoadPlanAsync(w.F, id)).IsActive);
    }

    // A client can never open the edit page of a plan, even their own.
    [TestMethod]
    public async Task GivenAClient_WhenTheyOpenTheEditPage_ThenAccessIsDenied()
    {
        var w = await WorldAsync();
        using var _ = w.F;
        var id = await AddPlanAsync(w.F, w.Trainer, w.Client, "Client plan");
        using var http = As(w.F, AppRoles.Client, w.Client);

        var edit = await http.GetAsync($"/WorkoutPlans/Edit/{id}");

        Assert.AreEqual(HttpStatusCode.Redirect, edit.StatusCode);
        Assert.AreEqual("/Error/AccessDenied", edit.Headers.Location!.AbsolutePath);
    }

    // The client sees an active plan, but without Edit or Archive buttons (read-only).
    [TestMethod]
    public async Task GivenActivePlan_WhenClientOpensPlans_ThenItIsShownWithoutEditOrArchiveButtons()
    {
        var w = await WorldAsync();
        using var _ = w.F;
        var id = await AddPlanAsync(w.F, w.Trainer, w.Client, "Visible plan");
        using var http = As(w.F, AppRoles.Client, w.Client);

        var html = await (await http.GetAsync("/WorkoutPlans")).Content.ReadAsStringAsync();

        Assert.IsTrue(html.Contains("Visible plan"));
        Assert.IsFalse(html.Contains($"/WorkoutPlans/Edit/{id}"));
        Assert.IsFalse(html.Contains($"/WorkoutPlans/Archive/{id}"));
    }

    // The Gherkin scenario: after the trainer archives, the client sees it under "Past plans".
    [TestMethod]
    public async Task GivenTrainerArchivedAPlan_WhenClientOpensPlans_ThenItAppearsUnderPastPlansNotAsActive()
    {
        var w = await WorldAsync();
        using var _ = w.F;
        var id = await AddPlanAsync(w.F, w.Trainer, w.Client, "Old plan");
        using (var trainerHttp = As(w.F, AppRoles.Trainer, w.Trainer))
        {
            await FormHelper.PostFormAsync(trainerHttp, "/WorkoutPlans/Create", $"/WorkoutPlans/Archive/{id}", NoFields);
        }
        using var http = As(w.F, AppRoles.Client, w.Client);

        var html = await (await http.GetAsync("/WorkoutPlans")).Content.ReadAsStringAsync();

        // The plan is still in the history, under a "Past plans" heading, and no longer labelled Active.
        Assert.IsTrue(html.Contains("Old plan"));
        Assert.IsTrue(html.Contains("Past plans"));
        Assert.IsFalse(html.Contains("pill-success"));
    }
}