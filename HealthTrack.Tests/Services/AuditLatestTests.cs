using System.Reflection;
using HealthTrack.Models;
using HealthTrack.Services;

namespace HealthTrack.Tests.Services;

/// <summary>REQ-FUNC-4.6: IAuditService.GetLatestAsync, the newest audit rows for the Administrator's activity panel.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AuditLatestTests : AdminUserServiceTestBase
{
    private static readonly DateTime T0 = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);

    private void SeedRows(int count, string? userId, Func<int, DateTime>? at = null)
    {
        using var db = Context();
        for (var i = 0; i < count; i++)
        {
            db.AuditLogs.Add(new AuditLog { UserId = userId, Action = $"Action{i:000}", CreatedAt = at?.Invoke(i) ?? T0.AddMinutes(i) });
        }

        db.SaveChanges();
    }

    private async Task<IReadOnlyList<AuditEntryDto>> LatestAsync(int count = 50)
    {
        using var db = Context();
        return await new AuditService(db, TimeProvider.System).GetLatestAsync(count);
    }

    [TestMethod]
    public async Task With60Rows_ReturnsExactly50_NewestFirst()
    {
        var user = AddUser("Alice Client", AppRoles.Client);
        SeedRows(60, user);

        var latest = await LatestAsync();

        Assert.HasCount(50, latest);
        Assert.AreEqual("Action059", latest[0].Action);
        Assert.AreEqual("Action010", latest[^1].Action);
        Assert.AreEqual("Alice Client", latest[0].ActorName);
    }

    [TestMethod]
    public async Task EqualTimes_AreOrderedByIdDescending()
    {
        SeedRows(5, null, _ => T0);

        var latest = await LatestAsync();

        CollectionAssert.AreEqual(new[] { "Action004", "Action003", "Action002", "Action001", "Action000" }, latest.Select(e => e.Action).ToArray());
    }

    [TestMethod]
    public async Task RowWithoutAUser_HasNoActorAtAll()
    {
        SeedRows(1, null);

        var entry = (await LatestAsync()).Single();

        Assert.IsNull(entry.ActorName);
        Assert.IsNull(entry.ActorEmail);
    }

    [TestMethod]
    public async Task CountAbove100_IsCappedAt100()
    {
        SeedRows(120, null);

        Assert.HasCount(100, await LatestAsync(500));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public async Task CountBelowOne_IsRejected(int count)
    {
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(async () => await LatestAsync(count));
    }

    [TestMethod]
    public void AuditEntryDto_CarriesNoDetailAndNoIds()
    {
        var names = typeof(AuditEntryDto).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).ToList();

        CollectionAssert.AreEquivalent(new[] { "ActorName", "ActorEmail", "Action", "CreatedAt" }, names);
    }

    [TestMethod]
    public async Task GetLatest_AppliesOrderAndTakeInSql_WithANarrowProjection()
    {
        SeedRows(60, AddUser("Alice Client", AppRoles.Client));

        var sql = await CaptureSqlAsync(async db => await new AuditService(db, TimeProvider.System).GetLatestAsync(50));

        var command = sql.Single();
        Assert.IsTrue(command.Contains("TOP(") || command.Contains("FETCH"), "Take must run in SQL:\n" + command);
        Assert.Contains("ORDER BY", command);
        foreach (var column in new[] { "Detail", "PasswordHash", "SecurityStamp", "PhoneNumber" })
        {
            Assert.DoesNotContain(column, command, $"The query read {column}:\n{command}");
        }
    }
}
