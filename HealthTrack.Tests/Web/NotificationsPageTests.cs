using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using HealthTrack.Controllers;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewComponents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HealthTrack.Tests.Web;

// Component 8 presentation (REQ-FUNC-8.4, REQ-NF-PERF-1.2, REQ-NF-RELY-5.2): the page, the bell, ownership.
[TestClass]
[TestCategory("Database")]
public sealed partial class NotificationsPageTests
{
    [GeneratedRegex("<div class=\"notif-item( unread)?\"")]
    private static partial Regex Item();

    [GeneratedRegex("<a\\b[^>]*\\bclass=\"[^\"]*\\bbell\\b[^\"]*\"[^>]*\\bhref=\"/Notifications\"[^>]*>", RegexOptions.Singleline)]
    private static partial Regex BellAnchor();

    [GeneratedRegex("<span class=\"badge-dot\">([^<]*)</span>")]
    private static partial Regex Badge();

    private static HttpClient ClientFor(HealthTrackFactory factory, string userId)
    {
        var client = factory.CreateTestClient(AppRoles.Client);
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return client;
    }

    private static async Task SeedAsync(HealthTrackFactory factory, string userId, params (string Message, bool Read, int MinutesAgo)[] rows)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Notifications.AddRange(rows.Select(r => new Notification
        {
            UserId = userId, Message = r.Message, IsRead = r.Read, CreatedAt = DateTime.UtcNow.AddMinutes(-r.MinutesAgo)
        }));
        await db.SaveChangesAsync();
    }

    private static async Task<List<Notification>> RowsAsync(HealthTrackFactory factory, string userId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Notifications
            .AsNoTracking().Where(n => n.UserId == userId).OrderBy(n => n.Id).ToListAsync();
    }

    private static async Task<string> PageAsync(HttpClient client, string url) =>
        await (await client.GetAsync(url)).Content.ReadAsStringAsync();

    // 3. Owner only, newest first, `unread` class only on unread rows.
    [TestMethod]
    public async Task GivenTwoUsers_WhenAOpensTheirPage_ThenOnlyAsRowsShowNewestFirstWithUnreadMarked()
    {
        using var factory = new HealthTrackFactory();
        var a = await factory.CreateUserAsync("np-a@test.local", "Str0ng!Pass", AppRoles.Client);
        var b = await factory.CreateUserAsync("np-b@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(factory, a, ("OLDEST-A", false, 30), ("MIDDLE-A", true, 20), ("NEWEST-A", false, 10));
        await SeedAsync(factory, b, ("SECRET-B", false, 5));
        using var client = ClientFor(factory, a);

        var html = await PageAsync(client, "/Notifications");

        Assert.DoesNotContain("SECRET-B", html);
        Assert.HasCount(3, Item().Matches(html));
        Assert.AreEqual(2, Item().Matches(html).Count(m => m.Groups[1].Success));
        Assert.IsLessThan(html.IndexOf("MIDDLE-A", StringComparison.Ordinal), html.IndexOf("NEWEST-A", StringComparison.Ordinal));
        Assert.IsLessThan(html.IndexOf("OLDEST-A", StringComparison.Ordinal), html.IndexOf("MIDDLE-A", StringComparison.Ordinal));
    }

    // 4. Paging: 10 per page, clamped, never a 500.
    [TestMethod]
    public async Task GivenTwelveNotifications_WhenPaging_ThenTenThenTwoAndBadPagesNeverFail()
    {
        using var factory = new HealthTrackFactory();
        var a = await factory.CreateUserAsync("np-page@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(factory, a, Enumerable.Range(0, 12).Select(i => ($"msg{i}", true, i)).ToArray());
        using var client = ClientFor(factory, a);

        Assert.HasCount(10, Item().Matches(await PageAsync(client, "/Notifications?page=1")));
        Assert.HasCount(2, Item().Matches(await PageAsync(client, "/Notifications?page=2")));
        Assert.HasCount(2, Item().Matches(await PageAsync(client, "/Notifications?page=99")));
        foreach (var bad in new[] { "abc", "-1" })
        {
            Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync($"/Notifications?page={bad}")).StatusCode, bad);
        }
    }

    // 5. Acceptance: mark all as read clears the bell and the database, for this user only.
    [TestMethod]
    public async Task GivenThreeUnread_WhenMarkAllRead_ThenBellShowsNoBadgeAndOtherUsersAreUntouched()
    {
        using var factory = new HealthTrackFactory();
        var a = await factory.CreateUserAsync("np-all-a@test.local", "Str0ng!Pass", AppRoles.Client);
        var b = await factory.CreateUserAsync("np-all-b@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(factory, a, ("a1", false, 3), ("a2", false, 2), ("a3", false, 1));
        await SeedAsync(factory, b, ("b1", false, 1));
        using var client = ClientFor(factory, a);

        var post = await FormHelper.PostFormAsync(client, "/Notifications", "/Notifications/MarkAllRead", []);
        var html = await PageAsync(client, "/Notifications");

        Assert.AreEqual(HttpStatusCode.Redirect, post.StatusCode);
        Assert.IsFalse(Badge().IsMatch(html));
        StringAssert.Contains(html, "aria-label=\"Notifications\"");
        Assert.IsTrue((await RowsAsync(factory, a)).All(n => n.IsRead));
        Assert.IsFalse((await RowsAsync(factory, b)).Single().IsRead);
    }

    // 6. One row, and never someone else's row.
    [TestMethod]
    public async Task GivenOwnAndForeignRows_WhenMarkRead_ThenOnlyTheOwnRowChangesAndForeignGivesNormalRedirect()
    {
        using var factory = new HealthTrackFactory();
        var a = await factory.CreateUserAsync("np-one-a@test.local", "Str0ng!Pass", AppRoles.Client);
        var b = await factory.CreateUserAsync("np-one-b@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(factory, a, ("a1", false, 3), ("a2", false, 2), ("a3", false, 1));
        await SeedAsync(factory, b, ("b1", false, 1));
        var own = (await RowsAsync(factory, a))[0].Id;
        var foreign = (await RowsAsync(factory, b)).Single().Id;
        using var client = ClientFor(factory, a);

        var ownPost = await FormHelper.PostFormAsync(client, "/Notifications", "/Notifications/MarkRead", [new("id", own.ToString())]);
        var html = await PageAsync(client, "/Notifications");
        var foreignPost = await FormHelper.PostFormAsync(client, "/Notifications", "/Notifications/MarkRead", [new("id", foreign.ToString())]);

        Assert.AreEqual(HttpStatusCode.Redirect, ownPost.StatusCode);
        Assert.AreEqual(HttpStatusCode.Redirect, foreignPost.StatusCode);
        Assert.AreEqual(ownPost.Headers.Location?.ToString(), foreignPost.Headers.Location?.ToString());
        Assert.AreEqual("2", Badge().Match(html).Groups[1].Value);
        Assert.AreEqual(2, (await RowsAsync(factory, a)).Count(n => !n.IsRead));
        Assert.IsFalse((await RowsAsync(factory, b)).Single().IsRead);
    }

    // 7. Security: token required, anonymous users cannot read or change anything.
    [TestMethod]
    public async Task GivenNoTokenOrNoSignIn_WhenPostingOrReading_ThenItIsRejectedAndDataIsUnchanged()
    {
        using var factory = new HealthTrackFactory();
        var a = await factory.CreateUserAsync("np-sec@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(factory, a, ("a1", false, 1));
        using var client = ClientFor(factory, a);
        using var anonymous = factory.CreateTestClient();

        var noToken = await FormHelper.PostFormAsync(client, "/Notifications", "/Notifications/MarkAllRead", [], withToken: false);
        var anonGet = await anonymous.GetAsync("/Notifications");
        var anonPost = await anonymous.PostAsync("/Notifications/MarkAllRead", new FormUrlEncodedContent([]));

        Assert.AreEqual(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.AreEqual(HttpStatusCode.Redirect, anonGet.StatusCode);
        StringAssert.Contains(anonGet.Headers.Location?.ToString() ?? "", "/Account/Login");
        Assert.IsFalse(anonPost.IsSuccessStatusCode);
        Assert.IsFalse((await RowsAsync(factory, a)).Single().IsRead);
    }

    // 8. The bell: one anchor, count, cap, no badge at zero.
    [TestMethod]
    public async Task GivenUnreadCounts_WhenAnyPageLoads_ThenOneBellShowsTheCountCappedAt99Plus()
    {
        using var factory = new HealthTrackFactory();
        var three = await factory.CreateUserAsync("np-bell3@test.local", "Str0ng!Pass", AppRoles.Client);
        var zero = await factory.CreateUserAsync("np-bell0@test.local", "Str0ng!Pass", AppRoles.Client);
        var many = await factory.CreateUserAsync("np-bell120@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(factory, three, ("1", false, 1), ("2", false, 2), ("3", false, 3));
        await SeedAsync(factory, many, Enumerable.Range(0, 120).Select(i => ($"m{i}", false, i)).ToArray());

        var threeHtml = await PageAsync(ClientFor(factory, three), "/Dashboard/Client");
        var zeroHtml = await PageAsync(ClientFor(factory, zero), "/Dashboard/Client");
        var manyHtml = await PageAsync(ClientFor(factory, many), "/Notifications");

        Assert.HasCount(1, BellAnchor().Matches(threeHtml));
        StringAssert.Contains(threeHtml, "aria-label=\"Notifications, 3 unread\"");
        Assert.AreEqual("3", Badge().Match(threeHtml).Groups[1].Value);
        Assert.HasCount(1, BellAnchor().Matches(zeroHtml));
        Assert.DoesNotContain("badge-dot", zeroHtml);
        Assert.HasCount(1, BellAnchor().Matches(manyHtml));
        Assert.AreEqual("99+", WebUtility.HtmlDecode(Badge().Match(manyHtml).Groups[1].Value));
    }

    // "Mark all as read" depends on ALL unread rows, not only the ones on the current page.
    [TestMethod]
    public async Task GivenOnlyAnOlderPageHasUnread_WhenPageOneOpens_ThenMarkAllShowsAndIsGoneAfterwards()
    {
        using var factory = new HealthTrackFactory();
        var a = await factory.CreateUserAsync("np-markall@test.local", "Str0ng!Pass", AppRoles.Client);
        var rows = Enumerable.Range(0, 12).Select(i => ($"msg{i}", i != 11, i)).ToArray();   // only the oldest (page 2) is unread
        await SeedAsync(factory, a, rows);
        using var client = ClientFor(factory, a);

        var before = await PageAsync(client, "/Notifications?page=1");
        await FormHelper.PostFormAsync(client, "/Notifications", "/Notifications/MarkAllRead", []);
        var after = await PageAsync(client, "/Notifications?page=1");

        StringAssert.Contains(before, "Mark all as read");
        Assert.IsTrue((await RowsAsync(factory, a)).All(n => n.IsRead));
        Assert.DoesNotContain("Mark all as read", after);
    }

    [TestMethod]
    public async Task GivenNoUnreadAnywhere_WhenThePageOpens_ThenMarkAllIsNotShown()
    {
        using var factory = new HealthTrackFactory();
        var a = await factory.CreateUserAsync("np-markall0@test.local", "Str0ng!Pass", AppRoles.Client);
        await SeedAsync(factory, a, ("read", true, 1));
        using var client = ClientFor(factory, a);

        Assert.DoesNotContain("Mark all as read", await PageAsync(client, "/Notifications"));
    }
}

// 9 and 10: the bell never breaks a page, and the controller keeps to the layering (REQ-NF-RELY-5.2).
[TestClass]
public sealed class NotificationsLayeringAndBellTests
{
    [TestMethod]
    public void NotificationsController_TakesNeitherDbContextNorUserManager()
    {
        var parameters = typeof(NotificationsController).GetConstructors().SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType).ToList();

        Assert.DoesNotContain(typeof(ApplicationDbContext), parameters);
        Assert.DoesNotContain(typeof(UserManager<ApplicationUser>), parameters);
    }

    // A failing count must not break the page: no badge, error logged.
    [TestMethod]
    public async Task GivenTheCountThrows_WhenTheBellRenders_ThenItHasNoBadgeAndLogsTheError()
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("HealthTrack_BellFail_" + Guid.NewGuid()).Options);
        db.Dispose();   // any query on a disposed context throws
        var logs = new TestLoggerProvider();
        var component = new NotificationBellViewComponent(
            new NotificationService(db), LoggerFactory.Create(b => b.AddProvider(logs)).CreateLogger<NotificationBellViewComponent>());
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "u1")], "Test"))
        };
        var viewContext = new ViewContext(
            new ActionContext(http, new RouteData(), new ActionDescriptor()),
            new NullView(),
            new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()),
            new TempDataDictionary(http, new NullTempDataProvider()),
            TextWriter.Null,
            new HtmlHelperOptions());
        component.ViewComponentContext = new ViewComponentContext { ViewContext = viewContext };

        var result = await component.InvokeAsync();

        var view = (ViewViewComponentResult)result;
        Assert.AreEqual(0, view.ViewData?.Model);
        Assert.IsTrue(logs.Entries.Any(e => e.Level == LogLevel.Error && e.Exception is not null));
    }

    private sealed class NullView : IView
    {
        public string Path => "null";
        public Task RenderAsync(ViewContext context) => Task.CompletedTask;
    }

    private sealed class NullTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
