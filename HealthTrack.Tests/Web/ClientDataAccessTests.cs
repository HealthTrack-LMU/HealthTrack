using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>
/// BR-02, BR-03, BR-08 end to end. No real client-data page exists yet, so these use the test-only route
/// /__test/clients/{clientId}/workout-logs (ClientDataProbeController, registered in the test host only).
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class ClientDataAccessTests
{
    private static async Task<(HealthTrackFactory F, string Client, string Other, string Trainer, string Stranger, string Admin)> WorldAsync()
    {
        var f = new HealthTrackFactory();
        var client = await f.CreateUserAsync("cd-c1@test.local", "Str0ng!Pass", AppRoles.Client);
        var other = await f.CreateUserAsync("cd-c2@test.local", "Str0ng!Pass", AppRoles.Client);
        var trainer = await f.CreateUserAsync("cd-t1@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var stranger = await f.CreateUserAsync("cd-t2@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var admin = await f.CreateUserAsync("cd-a@test.local", "Str0ng!Pass", AppRoles.Administrator);
        using var scope = f.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users
            .Where(u => u.Id == client).ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, trainer));
        return (f, client, other, trainer, stranger, admin);
    }

    private static async Task<HttpResponseMessage> GetAsync(HealthTrackFactory f, string role, string userId, string clientId)
    {
        using var http = f.CreateTestClient(role);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return await http.GetAsync($"/__test/clients/{clientId}/workout-logs");
    }

    // Forbid goes through the cookie scheme: 302 to /Error/AccessDenied, which renders the 403 page.
    private static async Task<HttpResponseMessage> FollowDeniedAsync(HttpResponseMessage first, HealthTrackFactory f)
    {
        Assert.AreEqual(HttpStatusCode.Redirect, first.StatusCode);
        Assert.AreEqual("/Error/AccessDenied", first.Headers.Location!.AbsolutePath);
        using var http = f.CreateTestClient();
        return await http.GetAsync(first.Headers.Location);
    }

    [TestMethod]
    public async Task OwnerAndAssignedTrainer_AreAllowed()
    {
        var w = await WorldAsync();
        using var _ = w.F;
        Assert.AreEqual(HttpStatusCode.OK, (await GetAsync(w.F, AppRoles.Client, w.Client, w.Client)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await GetAsync(w.F, AppRoles.Trainer, w.Trainer, w.Client)).StatusCode);
    }

    [TestMethod]
    public async Task Administrator_GetsAccessDenied403_NoData()
    {
        var w = await WorldAsync();
        using var _ = w.F;
        var response = await FollowDeniedAsync(await GetAsync(w.F, AppRoles.Administrator, w.Admin, w.Client), w.F);

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.IsFalse((await response.Content.ReadAsStringAsync()).Contains("logs"));
    }

    [TestMethod]
    public async Task OtherClient_AndUnassignedTrainer_AreDenied()
    {
        var w = await WorldAsync();
        using var _ = w.F;
        Assert.AreEqual(HttpStatusCode.Forbidden, (await FollowDeniedAsync(await GetAsync(w.F, AppRoles.Client, w.Other, w.Client), w.F)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await FollowDeniedAsync(await GetAsync(w.F, AppRoles.Trainer, w.Stranger, w.Client), w.F)).StatusCode);
    }

    [TestMethod]
    public async Task Anonymous_IsRedirectedToLogin_NotAccessDenied()
    {
        using var f = new HealthTrackFactory(useTestAuthentication: false);
        using var http = f.CreateTestClient();

        var response = await http.GetAsync("/__test/clients/someone/workout-logs");

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/Account/Login", response.Headers.Location!.AbsolutePath);
    }
}
