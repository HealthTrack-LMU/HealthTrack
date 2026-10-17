using System.Reflection;
using System.Security.Claims;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>Ownership rules (BR-02, BR-03, BR-08) against real LocalDB rows: two clients, two trainers, an administrator.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AccessScopeServiceTests
{
    private sealed record World(
        HealthTrackFactory Factory, string C1, string C2, string C3Ended, string T1, string T2, string Admin,
        int LogC1, int LogC2, int LogC3);

    // C1 -> T1, C2 -> T2, C3 had T1 and was unassigned (TrainerId null): the SRS has no "ended" flag, unassigning is the end.
    private static async Task<World> CreateWorldAsync()
    {
        var f = new HealthTrackFactory();
        var c1 = await f.CreateUserAsync("c1@test.local", "Str0ng!Pass", AppRoles.Client);
        var c2 = await f.CreateUserAsync("c2@test.local", "Str0ng!Pass", AppRoles.Client);
        var c3 = await f.CreateUserAsync("c3@test.local", "Str0ng!Pass", AppRoles.Client);
        var t1 = await f.CreateUserAsync("t1@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var t2 = await f.CreateUserAsync("t2@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var admin = await f.CreateUserAsync("adm@test.local", "Str0ng!Pass", AppRoles.Administrator);

        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Users.Where(u => u.Id == c1).ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, t1));
        await db.Users.Where(u => u.Id == c2).ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, t2));
        await db.Users.Where(u => u.Id == c3).ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, t1));
        await db.Users.Where(u => u.Id == c3).ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, (string?)null));

        WorkoutLog Log(string client) => new() { ClientId = client, ExerciseName = "Run", LogDate = new DateOnly(2026, 1, 1), DurationMinutes = 30, CaloriesBurned = 200 };
        var l1 = Log(c1); var l2 = Log(c2); var l3 = Log(c3);
        db.WorkoutLogs.AddRange(l1, l2, l3);
        await db.SaveChangesAsync();

        return new World(f, c1, c2, c3, t1, t2, admin, l1.Id, l2.Id, l3.Id);
    }

    private static (IAccessScopeService Service, ApplicationDbContext Db, IServiceScope Scope) For(World w, string? userId, string? role)
    {
        var scope = w.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var http = new DefaultHttpContext();
        if (userId is not null && role is not null)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Role, role)], "Test"));
        }

        return (new AccessScopeService(new HttpContextAccessor { HttpContext = http }, db), db, scope);
    }

    private static Task<List<int>> VisibleLogs(IAccessScopeService s, ApplicationDbContext db) =>
        s.ScopeToCurrentUser(db.WorkoutLogs, l => l.ClientId).Select(l => l.Id).ToListAsync();

    [TestMethod]
    public async Task Client_SeesOnlyOwnRows()
    {
        var world = await CreateWorldAsync();
        using var _ = world.Factory;
        var (s, db, scope) = For(world, world.C1, AppRoles.Client);
        using var __ = scope;

        CollectionAssert.AreEqual(new[] { world.LogC1 }, await VisibleLogs(s, db));
    }

    [TestMethod]
    public async Task Trainer_SeesOnlyActivelyAssignedClients()
    {
        var world = await CreateWorldAsync();
        using var _ = world.Factory;
        var (s, db, scope) = For(world, world.T1, AppRoles.Trainer);
        using var __ = scope;

        // C1 only: not C2 (other trainer), not C3 (assignment ended).
        CollectionAssert.AreEqual(new[] { world.LogC1 }, await VisibleLogs(s, db));
    }

    [TestMethod]
    public async Task Trainer_WithNoClients_SeesNothing()
    {
        var world = await CreateWorldAsync();
        using var _ = world.Factory;
        var other = await world.Factory.CreateUserAsync("t3@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var (s, db, scope) = For(world, other, AppRoles.Trainer);
        using var __ = scope;

        Assert.IsEmpty(await VisibleLogs(s, db));
    }

    [TestMethod]
    public async Task CanAccessClient_SelfAndAssignedTrainerOnly()
    {
        var world = await CreateWorldAsync();
        using var _ = world.Factory;

        async Task<bool> Can(string user, string role, string target)
        {
            var (s, _, scope) = For(world, user, role);
            using var __ = scope;
            return await s.CanAccessClientAsync(target);
        }

        Assert.IsTrue(await Can(world.C1, AppRoles.Client, world.C1), "self");
        Assert.IsTrue(await Can(world.T1, AppRoles.Trainer, world.C1), "assigned trainer");
        Assert.IsFalse(await Can(world.C1, AppRoles.Client, world.C2), "another client");
        Assert.IsFalse(await Can(world.T2, AppRoles.Trainer, world.C1), "unassigned trainer");
        Assert.IsFalse(await Can(world.T1, AppRoles.Trainer, world.C3Ended), "ended assignment");
        Assert.IsFalse(await Can(world.Admin, AppRoles.Administrator, world.C1), "administrator (BR-08)");
        Assert.IsFalse(await Can(world.C1, AppRoles.Client, "no-such-user"), "nonexistent id");
    }

    [TestMethod]
    public async Task NonexistentAndForbiddenIds_GiveTheSameOutcome()
    {
        var world = await CreateWorldAsync();
        using var _ = world.Factory;
        var (s, db, scope) = For(world, world.C1, AppRoles.Client);
        using var __ = scope;

        var forbidden = await s.CanAccessClientAsync(world.C2);
        var missing = await s.CanAccessClientAsync("does-not-exist");
        var forbiddenRow = await s.ScopeToCurrentUser(db.WorkoutLogs, l => l.ClientId).FirstOrDefaultAsync(l => l.Id == world.LogC2);
        var missingRow = await s.ScopeToCurrentUser(db.WorkoutLogs, l => l.ClientId).FirstOrDefaultAsync(l => l.Id == 999999);

        Assert.AreEqual(forbidden, missing);
        Assert.IsNull(forbiddenRow);
        Assert.IsNull(missingRow);
    }

    [TestMethod]
    public async Task Administrator_GetsNoRows_ButAggregateCounts()
    {
        var world = await CreateWorldAsync();
        using var _ = world.Factory;
        var (s, db, scope) = For(world, world.Admin, AppRoles.Administrator);
        using var __ = scope;

        Assert.IsEmpty(await VisibleLogs(s, db));

        var counts = await s.GetAggregateCountsAsync();
        Assert.IsNotNull(counts);
        Assert.AreEqual(await db.WorkoutLogs.CountAsync(), counts.WorkoutLogs);
        Assert.IsGreaterThanOrEqualTo(3, counts.WorkoutLogs);
        Assert.IsGreaterThanOrEqualTo(3, counts.Clients);
        Assert.IsGreaterThanOrEqualTo(2, counts.Trainers);

        // Counts only: every public property of the result is a plain int, so no row-level data can leak through it.
        var props = typeof(AggregateCounts).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        Assert.IsTrue(props.All(p => p.PropertyType == typeof(int)), "AggregateCounts must expose only integer counts.");
    }

    [TestMethod]
    public async Task AggregateCounts_AreNotAvailableToNonAdministrators()
    {
        var world = await CreateWorldAsync();
        using var _ = world.Factory;
        var (s, _, scope) = For(world, world.T1, AppRoles.Trainer);
        using var __ = scope;

        Assert.IsNull(await s.GetAggregateCountsAsync());
    }

    [TestMethod]
    public async Task Anonymous_SeesNothing_AndCanAccessNothing()
    {
        var world = await CreateWorldAsync();
        using var _ = world.Factory;
        var (s, db, scope) = For(world, null, null);
        using var __ = scope;

        Assert.IsNull(s.UserId);
        Assert.IsEmpty(await VisibleLogs(s, db));
        Assert.IsFalse(await s.CanAccessClientAsync(world.C1));
    }
}
