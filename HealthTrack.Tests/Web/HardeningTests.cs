using System.Net;
using System.Text.Json;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HealthTrack.Tests.Web;

/// <summary>Post-review hardening: privacy page, launch profile, anti-forgery cookie, no-store caching, audit ordering.</summary>
[TestClass]
public sealed class HardeningTests
{
    // ---- Part 2: launch profile (no database needed) ------------------------------------------------------------

    private static JsonElement Profiles()
    {
        var text = File.ReadAllText(Path.Combine(SourceScanTests.Root, "Properties", "launchSettings.json"));
        return JsonDocument.Parse(text).RootElement.GetProperty("profiles");
    }

    [TestMethod]
    public void FirstLaunchProfile_UsesHttps()
    {
        var first = Profiles().EnumerateObject().First();

        StringAssert.Contains(first.Value.GetProperty("applicationUrl").GetString(), "https://", $"profile '{first.Name}'");
    }

    [TestMethod]
    public void EveryProjectProfile_IncludesAnHttpsUrl()
    {
        var bad = Profiles().EnumerateObject()
            .Where(p => p.Value.GetProperty("commandName").GetString() == "Project")
            .Where(p => !(p.Value.GetProperty("applicationUrl").GetString() ?? "").Contains("https://"))
            .Select(p => p.Name)
            .ToList();

        Assert.IsEmpty(bad, "Profiles without an https URL: " + string.Join(", ", bad));
    }

    // ---- Parts 1, 3, 4 (web host) --------------------------------------------------------------------------------

    [TestMethod]
    [TestCategory("Database")]
    public async Task PrivacyPage_HasRealContent()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await client.GetAsync("/Home/Privacy");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsFalse(html.Contains("Use this page to detail your site"));
        foreach (var phrase in new[]
                 {
                     "Privacy notice", "What we collect", "How it is protected", "salted hash", "Who can see it",
                     "audit log", "Sharing", "not shared outside the app", "Retention and deactivation",
                     "ask an Administrator", "Not medical advice"
                 })
        {
            StringAssert.Contains(html, phrase);
        }

        StringAssert.Contains(html, ErrorPagesTests.MedicalNotice);
    }

    [TestMethod]
    [TestCategory("Database")]
    public async Task RegisterPage_LinksToPrivacyPage()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var html = await (await client.GetAsync("/Account/Register")).Content.ReadAsStringAsync();

        StringAssert.Contains(html, "href=\"/Home/Privacy\"");
    }

    [TestMethod]
    [TestCategory("Database")]
    public void AntiforgeryCookie_IsHttpOnly_Secure_Lax()
    {
        using var factory = new HealthTrackFactory();

        var cookie = factory.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie;

        Assert.IsTrue(cookie.HttpOnly);
        Assert.AreEqual(CookieSecurePolicy.Always, cookie.SecurePolicy);
        Assert.AreEqual(SameSiteMode.Lax, cookie.SameSite);
    }

    // Error pages come from ErrorController's own [ResponseCache(NoStore = true)] (no Pragma header), so Pragma is only required elsewhere.
    private static void AssertNoStore(HttpResponseMessage response, bool requirePragma = true)
    {
        var all = string.Join(" | ", response.Headers.Select(h => $"{h.Key}: {string.Join(",", h.Value)}"));
        var cacheControl = response.Headers.TryGetValues("Cache-Control", out var cc) ? string.Join(",", cc) : "";
        var pragma = response.Headers.TryGetValues("Pragma", out var pg) ? string.Join(",", pg) : "";
        StringAssert.Contains(cacheControl, "no-store", $"{response.RequestMessage!.RequestUri} headers: {all}");
        if (requirePragma)
        {
            StringAssert.Contains(pragma, "no-cache", $"{response.RequestMessage!.RequestUri} headers: {all}");
        }
    }

    [TestMethod]
    [TestCategory("Database")]
    public async Task AuthenticatedPage_IsNoStore()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(AppRoles.Client);

        var response = await client.GetAsync("/Dashboard/Client");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        AssertNoStore(response);
    }

    [TestMethod]
    [TestCategory("Database")]
    public async Task LoginPage_AndErrorPage_AreNoStore()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        AssertNoStore(await client.GetAsync("/Account/Login"));
        AssertNoStore(await client.GetAsync("/does-not-exist"), requirePragma: false);
    }

    [TestMethod]
    [TestCategory("Database")]
    public async Task StaticFiles_AreNotNoStore()
    {
        using var factory = new HealthTrackFactory(useTestAuthentication: false);
        using var client = factory.CreateTestClient();

        var response = await client.GetAsync("/css/site.css");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var cacheControl = response.Headers.TryGetValues("Cache-Control", out var v) ? string.Join(",", v) : "";
        Assert.IsFalse(cacheControl.Contains("no-store"), cacheControl);
    }

    // ---- Part 5: audit ordering ----------------------------------------------------------------------------------

    [TestMethod]
    [TestCategory("Database")]
    public async Task Record_SavesTheWholeContext_SoCallersMustCallItFirst()
    {
        using var factory = new HealthTrackFactory();
        var trainer = await factory.CreateUserAsync("ord-t@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var client = await factory.CreateUserAsync("ord-c@test.local", "Str0ng!Pass", AppRoles.Client);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(u => u.Id == client);
            user.FullName = "Staged Before Record";   // unrelated change, staged but not saved

            await new AuditService(db, TimeProvider.System).Record(trainer, client);
        }

        using var read = factory.Services.CreateScope();
        var check = read.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(1, await check.AuditLogs.CountAsync(a => a.Action == "TrainerViewedClient" && a.UserId == trainer));
        Assert.AreEqual("Staged Before Record", (await check.Users.SingleAsync(u => u.Id == client)).FullName);
    }
}
