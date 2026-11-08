using System.Reflection;
using HealthTrack.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>Guards that every controller can be built by the app's DI container, and that the Progress and Reports pages open.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class ControllerDependencyTests
{
    // A controller needing an unregistered service fails at request time with a 500, so catch it here by reflection.
    [TestMethod]
    public void EveryControllerConstructorParameter_IsResolvableFromTheContainer()
    {
        using var factory = new HealthTrackFactory();
        var isService = factory.Services.GetRequiredService<IServiceProviderIsService>();

        var missing = new List<string>();
        var controllers = typeof(Program).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(t));

        foreach (var controller in controllers)
        {
            var ctor = controller.GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
            if (ctor is null)
            {
                continue;
            }

            foreach (var parameter in ctor.GetParameters().Where(p => !p.HasDefaultValue))
            {
                if (!isService.IsService(parameter.ParameterType))
                {
                    missing.Add($"{controller.Name} needs {parameter.ParameterType.Name}");
                }
            }
        }

        Assert.IsEmpty(missing, "Unregistered controller dependencies: " + string.Join("; ", missing));
    }

    [TestMethod]
    public async Task GivenSignedInClient_WhenTheyOpenProgress_ThenPageLoads()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(AppRoles.Client);

        var response = await client.GetAsync("/Progress");
        var body = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("Something went wrong", body);
        // Only the real page has this; a "coming soon" stand-in route once shadowed ProgressController and hid a false green.
        Assert.Contains("Weight &amp; BMI trend", body);
    }

    [TestMethod]
    public async Task GivenSignedInTrainer_WhenTheyOpenReports_ThenTheyReachTheRealPerformancePage()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(AppRoles.Trainer);

        var index = await client.GetAsync("/Reports");
        var page = await client.GetAsync("/Reports/Performance");
        var body = await page.Content.ReadAsStringAsync();

        Assert.AreEqual(System.Net.HttpStatusCode.Redirect, index.StatusCode);
        Assert.AreEqual("/Reports/Performance", index.Headers.Location!.OriginalString);
        Assert.AreEqual(System.Net.HttpStatusCode.OK, page.StatusCode);
        Assert.DoesNotContain("Something went wrong", body);
        Assert.Contains("Client performance", body);
    }
}
