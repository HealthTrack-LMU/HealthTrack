using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthTrack.Tests.Web;

/// <summary>Error handling (REQ-NF-RELY-5.1, REQ-NF-SEC-3.8): friendly pages, correct status codes, no leaked details.</summary>
[TestClass]
[TestCategory("Database")]
public sealed partial class ErrorPagesTests
{
    internal const string MedicalNotice =
        "HealthTrack does not replace professional medical advice. Consult a qualified professional for medical concerns.";

    private static readonly string[] Leaks =
        ["secret detail 12345", "InvalidOperationException", "at HealthTrack", "Stack trace", "Development Mode"];

    internal static async Task<string> ReadAsync(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static void AssertNoLeaks(string body)
    {
        foreach (var leak in Leaks)
        {
            Assert.DoesNotContain(leak, body, StringComparison.OrdinalIgnoreCase, $"The page must not contain '{leak}'.");
        }
    }

    // 1. Unhandled exception: 500 and a friendly page, in every environment.
    [TestMethod]
    [DataRow("Development")]
    [DataRow("Production")]
    public async Task UnhandledException_Returns500FriendlyPage_WithoutLeakingDetails(string environment)
    {
        using var factory = new HealthTrackFactory(environment);
        using var client = factory.CreateTestClient();

        var response = await client.GetAsync("/__test/throw");
        var body = await ReadAsync(response);

        Assert.AreEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        StringAssert.Contains(body, "Something went wrong");
        StringAssert.Contains(body, "Reference");
        AssertNoLeaks(body);
    }

    // 2. The framework logs it once, at Error level, with the exception attached.
    [TestMethod]
    public async Task UnhandledException_IsLoggedOnceAtErrorLevelWithException()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient();

        await client.GetAsync("/__test/throw");

        var logged = factory.Logs.Entries
            .Where(e => e.Level == LogLevel.Error
                && e.Exception is InvalidOperationException ex && ex.Message == "secret detail 12345")
            .ToList();
        Assert.HasCount(1, logged, "The exception must be logged exactly once at Error level.");
    }

    // 3. Unknown URL.
    [TestMethod]
    public async Task UnknownUrl_Returns404FriendlyPage()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient();

        var response = await client.GetAsync("/does-not-exist");
        var body = await ReadAsync(response);

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        StringAssert.Contains(body, "Page not found");
        AssertNoLeaks(body);
    }

    // 4. Access denied page, with and without a signed-in user.
    [TestMethod]
    [DataRow(null)]
    [DataRow("Client")]
    public async Task AccessDeniedRoute_Returns403AccessDeniedPage(string? role)
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(role);

        var response = await client.GetAsync("/Error/AccessDenied");
        var body = await ReadAsync(response);

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        StringAssert.Contains(body, "You don't have access to this page");
    }

    // 5. A bare 403 from any action is re-executed into the Access Denied page.
    [TestMethod]
    public async Task Bare403_IsReExecutedIntoAccessDeniedPage()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient("Client");

        var response = await client.GetAsync("/__test/forbid");
        var body = await ReadAsync(response);

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        StringAssert.Contains(body, "You don't have access to this page");
    }

    // 6. Identity cookie sends users to the same page (SRS 4.1 route).
    [TestMethod]
    public void ApplicationCookie_AccessDeniedPath_IsErrorAccessDenied()
    {
        using var factory = new HealthTrackFactory();

        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);

        Assert.AreEqual("/Error/AccessDenied", options.AccessDeniedPath.Value);
    }

    // 9. Medical advice notice on the error pages (REQ-NF-SAFE-2.1).
    [TestMethod]
    [DataRow("/does-not-exist")]
    [DataRow("/__test/throw")]
    [DataRow("/Error/AccessDenied")]
    public async Task ErrorPages_ShowMedicalAdviceNotice(string url)
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient();

        var body = await ReadAsync(await client.GetAsync(url));

        StringAssert.Contains(body, MedicalNotice);
    }

    [TestMethod]
    public async Task ServerErrorPage_ShowsReferenceId()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient();

        var body = await ReadAsync(await client.GetAsync("/__test/throw"));

        Assert.IsTrue(ReferenceId().IsMatch(body), "The 500 page must show a Reference id.");
    }

    [GeneratedRegex(@"Reference[^<]*<[^>]*>\s*[0-9A-Za-z:\-]{6,}")]
    private static partial Regex ReferenceId();
}
