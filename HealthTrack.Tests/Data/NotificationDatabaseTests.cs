using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Tests.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Tests.Data;

/// <summary>
/// NotificationService against the real filtered unique index (UserId, ReminderKey) on a throwaway LocalDB database
/// (HealthTrack_Tests_&lt;guid&gt;, same pattern as DatabaseBehaviorTests). Inconclusive when LocalDB is unreachable.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class NotificationDatabaseTests
{
    private const string Server = "Server=(localdb)\\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=15";

    private string _connectionString = string.Empty;
    private bool _created;

    [TestInitialize]
    public void CreateDatabase()
    {
        try
        {
            using var probe = new SqlConnection($"{Server};Database=master");
            probe.Open();
        }
        catch (SqlException ex)
        {
            Assert.Inconclusive($"SQL Server LocalDB (localdb)\\MSSQLLocalDB is not reachable, so the database tests were skipped: {ex.Message}");
        }

        _connectionString = $"{Server};Database=HealthTrack_Tests_{Guid.NewGuid():N};MultipleActiveResultSets=true";
        _created = true;

        using var context = NewContext();
        context.Database.Migrate();
    }

    [TestCleanup]
    public void DropDatabase()
    {
        if (!_created)
        {
            return;
        }

        using var context = NewContext();
        context.Database.EnsureDeleted();
    }

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(_connectionString).Options);

    private string AddUser(string name)
    {
        var user = TestData.ValidUser();
        user.UserName = name;
        user.Email = $"{name}@example.com";
        using var context = NewContext();
        context.Users.Add(user);
        context.SaveChanges();
        return user.Id;
    }

    // 9. The service sees the unique index's error and reports Duplicate, not a failure.
    [TestMethod]
    public async Task GivenKeyExistsInDatabase_WhenAddedAgain_ThenResultIsDuplicateAndOneRowRemains()
    {
        var userId = AddUser("dupe");

        using var context = NewContext();
        var service = new NotificationService(context);
        var first = await service.AddAsync(userId, NotificationType.AppointmentReminder, "R", "APPT-24-5");
        var second = await service.AddAsync(userId, NotificationType.AppointmentReminder, "R", "APPT-24-5");

        Assert.AreEqual(AddResult.Created, first);
        Assert.AreEqual(AddResult.Duplicate, second);
        using var verify = NewContext();
        Assert.AreEqual(1, verify.Notifications.Count(n => n.UserId == userId && n.ReminderKey == "APPT-24-5"));
    }

    // 10. Two requests at once (separate contexts): one row, no exception.
    [TestMethod]
    public async Task GivenTwoConcurrentAdds_WhenSameNewKey_ThenExactlyOneRowAndNeitherThrows()
    {
        var userId = AddUser("race");

        for (var round = 0; round < 5; round++)
        {
            var key = $"APPT-24-{100 + round}";
            using var contextA = NewContext();
            using var contextB = NewContext();
            var a = new NotificationService(contextA);
            var b = new NotificationService(contextB);

            var results = await Task.WhenAll(
                Task.Run(() => a.AddAsync(userId, NotificationType.AppointmentReminder, "R", key)),
                Task.Run(() => b.AddAsync(userId, NotificationType.AppointmentReminder, "R", key)));

            Assert.AreEqual(1, results.Count(r => r == AddResult.Created), key);
            Assert.DoesNotContain(AddResult.Failed, results, key);
            using var verify = NewContext();
            Assert.AreEqual(1, verify.Notifications.Count(n => n.UserId == userId && n.ReminderKey == key), key);
        }
    }
}
