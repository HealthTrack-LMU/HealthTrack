using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>Controllable UTC clock for tests.</summary>
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>REQ-NF-SEC-3.10: AuditService.Record writes one append-only row per Trainer view (LocalDB).</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AuditRecordTests
{
    private static readonly DateTimeOffset Moment = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

    private static async Task<(HealthTrackFactory F, string Trainer, string Client)> WorldAsync()
    {
        var f = new HealthTrackFactory();
        var t = await f.CreateUserAsync("audit-t@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var c = await f.CreateUserAsync("audit-c@test.local", "Str0ng!Pass", AppRoles.Client);
        return (f, t, c);
    }

    private static AuditService Service(IServiceScope scope) =>
        new(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), new FixedTimeProvider(Moment));

    private static ApplicationDbContext Db(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    [TestMethod]
    public async Task Record_WritesOneRow_WithTrainerClientAndUtcTime()
    {
        var (f, trainer, client) = await WorldAsync();
        using var _ = f;
        using (var scope = f.Services.CreateScope())
        {
            await Service(scope).Record(trainer, client);
        }

        using var read = f.Services.CreateScope();
        var rows = await Db(read).AuditLogs.Where(a => a.Action == "TrainerViewedClient" && a.UserId == trainer).ToListAsync();
        Assert.HasCount(1, rows);
        Assert.AreEqual(trainer, rows[0].UserId);
        Assert.AreEqual(client, rows[0].Detail);
        Assert.AreEqual(Moment.UtcDateTime, rows[0].CreatedAt);
    }

    [TestMethod]
    public async Task Record_SameViewTwice_WritesTwoRows()
    {
        var (f, trainer, client) = await WorldAsync();
        using var _ = f;
        for (var i = 0; i < 2; i++)
        {
            using var scope = f.Services.CreateScope();
            await Service(scope).Record(trainer, client);
        }

        using var read = f.Services.CreateScope();
        Assert.AreEqual(2, await Db(read).AuditLogs.CountAsync(a => a.Action == "TrainerViewedClient" && a.UserId == trainer));
    }

    [TestMethod]
    [DataRow("", "c")]
    [DataRow(null, "c")]
    [DataRow("t", "")]
    [DataRow("t", " ")]
    public async Task Record_InvalidInput_ThrowsAndWritesNothing(string? trainer, string? client)
    {
        var (f, _, _) = await WorldAsync();
        using var factory = f;
        using var scope = f.Services.CreateScope();
        var before = await Db(scope).AuditLogs.CountAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => Service(scope).Record(trainer!, client!));

        Assert.AreEqual(before, await Db(scope).AuditLogs.CountAsync());
    }

    [TestMethod]
    public async Task Record_DatabaseFailure_Propagates()
    {
        var (f, _, client) = await WorldAsync();
        using var factory = f;
        using var scope = f.Services.CreateScope();

        // A trainer id that is not a user violates the UserId foreign key; the caller must see the failure.
        await Assert.ThrowsAsync<DbUpdateException>(() => Service(scope).Record("no-such-trainer", client));
    }

    [TestMethod]
    public void AuditLog_HasNoClinicalDataColumns()
    {
        var names = typeof(AuditLog).GetProperties().Select(p => p.Name).ToList();
        CollectionAssert.AreEquivalent(new[] { "Id", "UserId", "Action", "Detail", "CreatedAt", "User" }, names);
    }

    [TestMethod]
    public void AuditService_ExposesNoUpdateOrDelete()
    {
        var methods = typeof(IAuditService).GetMethods().Select(m => m.Name).OrderBy(n => n).ToList();
        // GetLatestAsync is the one read-only method (REQ-FUNC-4.6); nothing can update or delete a row.
        CollectionAssert.AreEqual(new[] { "GetLatestAsync", "LogAsync", "Record" }, methods);
    }

    [TestMethod]
    public async Task IsAssigned_TrueOnlyForCurrentTrainer()
    {
        var f = new HealthTrackFactory();
        using var _ = f;
        var t1 = await f.CreateUserAsync("ia-t1@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var t2 = await f.CreateUserAsync("ia-t2@test.local", "Str0ng!Pass", AppRoles.Trainer);
        var c = await f.CreateUserAsync("ia-c@test.local", "Str0ng!Pass", AppRoles.Client);
        using var scope = f.Services.CreateScope();
        var db = Db(scope);
        await db.Users.Where(u => u.Id == c).ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, t1));
        var svc = new AccessScopeService(new HttpContextAccessor(), db);

        Assert.IsTrue(await svc.IsAssignedAsync(t1, c));
        Assert.IsFalse(await svc.IsAssignedAsync(t2, c));
        Assert.IsFalse(await svc.IsAssignedAsync("", c));
        Assert.IsFalse(await svc.IsAssignedAsync(t1, "no-such-client"));
        await db.Users.Where(u => u.Id == c).ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, (string?)null));
        Assert.IsFalse(await svc.IsAssignedAsync(t1, c), "an ended assignment (TrainerId cleared) is not an assignment");
    }
}
