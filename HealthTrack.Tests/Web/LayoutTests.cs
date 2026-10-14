using System.Net;
using System.Text.RegularExpressions;
using HealthTrack.Models;

namespace HealthTrack.Tests.Web;

/// <summary>Shared layout: anonymous bar versus role-aware sidebar, bell and logout form (SRS 4.1).</summary>
[TestClass]
[TestCategory("Database")]
public sealed partial class LayoutTests
{
    // Expected sidebar links per role: label and literal URL (SRS 4.1), footer links included.
    private static readonly (string Label, string Href)[] Footer =
    [
        ("Notifications", "/Notifications"),
        ("Profile & settings", "/Manage")
    ];

    private static readonly Dictionary<string, (string Label, string Href)[]> RoleNav = new()
    {
        [AppRoles.Client] =
        [
            ("Dashboard", "/Dashboard/Client"), ("My Plans", "/WorkoutPlans"), ("My Logs", "/WorkoutLogs"),
            ("Appointments", "/Appointments"), ("Progress", "/Progress")
        ],
        [AppRoles.Trainer] =
        [
            ("Dashboard", "/Dashboard/Trainer"), ("My Clients", "/Dashboard/Trainer#clients"), ("Plans", "/WorkoutPlans"),
            ("Appointments", "/Appointments"), ("Reports", "/Reports")
        ],
        [AppRoles.Administrator] =
        [
            ("Dashboard", "/Dashboard/Admin"), ("Users", "/Admin/Users"), ("Reports", "/Reports")
        ]
    };

    private static List<(string Label, string Href)> SidebarLinks(string html) =>
        NavLink().Matches(html)
            .Select(m => (
                Label: Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(m.Groups["text"].Value, "<[^>]+>", " ")), @"\s+", " ").Trim(),
                Href: WebUtility.HtmlDecode(m.Groups["href"].Value)))
            .ToList();

    // 7. Anonymous visitor.
    [TestMethod]
    public async Task Home_Anonymous_ShowsLoginAndRegisterWithoutSidebar()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient();

        var response = await client.GetAsync("/Home/Privacy");
        var html = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        StringAssert.Contains(html, "href=\"/Account/Login\"");
        StringAssert.Contains(html, "href=\"/Account/Register\"");
        Assert.DoesNotContain("id=\"sidebar\"", html);
        Assert.IsEmpty(SidebarLinks(html), "Anonymous visitors must not see sidebar navigation.");
    }

    // 8. Each role sees exactly its own links, plus bell and logout form.
    [TestMethod]
    [DataRow(AppRoles.Client)]
    [DataRow(AppRoles.Trainer)]
    [DataRow(AppRoles.Administrator)]
    public async Task Home_SignedIn_ShowsExactlyTheRolesNavigation(string role)
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(role);

        var html = await (await client.GetAsync("/Home/Privacy")).Content.ReadAsStringAsync();

        var actual = SidebarLinks(html);
        var expected = RoleNav[role].Concat(Footer).ToList();
        CollectionAssert.AreEqual(expected, actual, $"Sidebar links for {role} differ from SRS 4.1.");
    }

    [TestMethod]
    [DataRow(AppRoles.Client)]
    [DataRow(AppRoles.Trainer)]
    [DataRow(AppRoles.Administrator)]
    public async Task Home_SignedIn_ShowsBellAndAntiForgeryLogoutForm(string role)
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(role);

        var html = await (await client.GetAsync("/Home/Privacy")).Content.ReadAsStringAsync();

        Assert.IsTrue(Bell().IsMatch(html), "The topbar must contain the notification bell linking to /Notifications.");
        var logout = LogoutForm().Match(html);
        Assert.IsTrue(logout.Success, "Log out must be a POST form to /Account/Logout.");
        StringAssert.Contains(logout.Value, "name=\"__RequestVerificationToken\"");
    }

    [TestMethod]
    public async Task Home_SignedIn_ShowsNameFromFullNameClaimAndRoleLabel()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(AppRoles.Trainer);

        var html = WebUtility.HtmlDecode(await (await client.GetAsync("/Home/Privacy")).Content.ReadAsStringAsync());

        StringAssert.Contains(html, "Test Trainer");
        StringAssert.Contains(html, "Trainer");
    }

    // Active link: request path starts with the link, marked with the active class and aria-current="page".
    [TestMethod]
    [DataRow(AppRoles.Client, "/Progress/__test", "Progress")]
    [DataRow(AppRoles.Trainer, "/Dashboard/Trainer/__test", "Dashboard")]
    public async Task ActiveLink_IsHighlightedWithAriaCurrent_AndOnlyThatOne(string role, string url, string expectedLabel)
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(role);

        var html = await (await client.GetAsync(url)).Content.ReadAsStringAsync();

        var active = ActiveNavLink().Matches(html).Select(m => WebUtility.HtmlDecode(Regex.Replace(m.Groups["text"].Value, "<[^>]+>", " ")).Trim()).ToList();
        CollectionAssert.AreEqual(new[] { expectedLabel }, active);
        StringAssert.Contains(html, "aria-current=\"page\"");
        Assert.HasCount(1, Regex.Matches(html, "aria-current=\"page\""));
    }

    // 9. Medical advice notice on the home page (REQ-NF-SAFE-2.1).
    [TestMethod]
    [DataRow(null)]
    [DataRow(AppRoles.Client)]
    public async Task Home_ShowsMedicalAdviceNotice(string? role)
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(role);

        var body = await ErrorPagesTests.ReadAsync(await client.GetAsync("/Home/Privacy"));

        StringAssert.Contains(body, ErrorPagesTests.MedicalNotice);
    }

    [GeneratedRegex("<a\\b[^>]*\\bclass=\"[^\"]*\\bnav-link\\b[^\"]*\"[^>]*\\bhref=\"(?<href>[^\"]*)\"[^>]*>(?<text>.*?)</a>", RegexOptions.Singleline)]
    private static partial Regex NavLink();

    [GeneratedRegex("<a\\b[^>]*\\bclass=\"[^\"]*\\bnav-link active\\b[^\"]*\"[^>]*>(?<text>.*?)</a>", RegexOptions.Singleline)]
    private static partial Regex ActiveNavLink();

    [GeneratedRegex("<a\\b[^>]*\\bclass=\"[^\"]*\\bbell\\b[^\"]*\"[^>]*\\bhref=\"/Notifications\"", RegexOptions.Singleline)]
    private static partial Regex Bell();

    [GeneratedRegex("<form\\b[^>]*\\bmethod=\"post\"[^>]*\\baction=\"/Account/Logout\"[^>]*>.*?</form>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex LogoutForm();
}
