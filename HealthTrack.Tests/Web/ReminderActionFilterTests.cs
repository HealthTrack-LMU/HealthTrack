using System.Security.Claims;
using HealthTrack.Data;
using HealthTrack.Filters;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-8.1: reminders are generated once per request for signed-in users, and never break a page.
[TestClass]
public sealed class ReminderActionFilterTests
{
    private const string UserId = "filter-user";
    private static readonly DateTime Now = new(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc);

    private sealed class FixedTime(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private static ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("HealthTrack_FilterTests_" + Guid.NewGuid()).Options);

    private static ActionExecutingContext ContextFor(ClaimsPrincipal user)
    {
        var http = new DefaultHttpContext { User = user };
        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        return new ActionExecutingContext(action, [], new Dictionary<string, object?>(), new object());
    }

    private static ClaimsPrincipal SignedIn() =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId)], "Test"));

    private static async Task<bool> RunAsync(ReminderActionFilter filter, ActionExecutingContext context)
    {
        var nextCalled = false;
        await filter.OnActionExecutionAsync(context, () =>
        {
            nextCalled = true;
            return Task.FromResult(new ActionExecutedContext(context, [], new object()));
        });
        return nextCalled;
    }

    private static ReminderActionFilter FilterFor(ApplicationDbContext db, TestLoggerProvider logs) =>
        new(new NotificationService(db), new FixedTime(Now),
            LoggerFactory.Create(b => b.AddProvider(logs)).CreateLogger<ReminderActionFilter>());

    private static async Task SeedAppointmentAsync(ApplicationDbContext db)
    {
        db.Users.Add(new ApplicationUser { Id = UserId, UserName = UserId, FullName = UserId });   // flags default to on
        db.Appointments.Add(new Appointment
        {
            Id = 7, ClientId = UserId, StartUtc = Now.AddHours(23), Status = AppointmentStatus.Approved
        });
        await db.SaveChangesAsync();
    }

    [TestMethod]
    public async Task GivenSignedInRequest_WhenFilterRuns_ThenRemindersAreGeneratedFromTheClockAndNextIsCalled()
    {
        using var db = NewContext();
        await SeedAppointmentAsync(db);

        var nextCalled = await RunAsync(FilterFor(db, new TestLoggerProvider()), ContextFor(SignedIn()));

        Assert.IsTrue(nextCalled);
        Assert.AreEqual(1, await db.Notifications.CountAsync(n => n.UserId == UserId && n.ReminderKey == "APPT-24-7"));
    }

    [TestMethod]
    public async Task GivenAnonymousRequest_WhenFilterRuns_ThenNothingIsGeneratedAndNextIsCalled()
    {
        using var db = NewContext();
        await SeedAppointmentAsync(db);

        var nextCalled = await RunAsync(FilterFor(db, new TestLoggerProvider()), ContextFor(new ClaimsPrincipal(new ClaimsIdentity())));

        Assert.IsTrue(nextCalled);
        Assert.AreEqual(0, await db.Notifications.CountAsync());
    }

    // A reminder failure must never break a page: the error is logged and the action still runs.
    [TestMethod]
    public async Task GivenTheServiceThrows_WhenFilterRuns_ThenErrorIsLoggedAndNextIsStillCalled()
    {
        var db = NewContext();
        var logs = new TestLoggerProvider();
        var filter = FilterFor(db, logs);
        db.Dispose();   // any query on a disposed context throws

        var nextCalled = await RunAsync(filter, ContextFor(SignedIn()));

        Assert.IsTrue(nextCalled);
        Assert.IsTrue(logs.Entries.Any(e => e.Level == LogLevel.Error && e.Exception is not null));
    }
}
