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

    // Real users, one Approved appointment 23 h away, an active workout item for today and one meal item.
    private (string UserId, int Appointment) SeedReminderData(DateTime now)
    {
        var client = AddUser("remclient");
        var provider = AddUser("remprovider");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, TimeZoneInfo.Local));   // the generator uses the local date
        using var context = NewContext();
        var appointment = new Appointment
        {
            ClientId = client, ProviderId = provider, StartUtc = now.AddHours(23), EndUtc = now.AddHours(24),
            Status = AppointmentStatus.Approved, ReasonEnc = "enc"
        };
        context.Appointments.Add(appointment);
        var workout = new WorkoutPlan { ClientId = client, TrainerId = provider, Title = "Plan", StartDate = today, EndDate = today.AddDays(7) };
        workout.Items.Add(new WorkoutPlanItem { DayOfWeek = today.DayOfWeek, ExerciseName = "Squats" });
        context.WorkoutPlans.Add(workout);
        var diet = new DietPlan { ClientId = client, TrainerId = provider, Title = "Diet", DailyCalorieTarget = 2000, StartDate = today, EndDate = today.AddDays(7) };
        diet.Items.Add(new DietPlanItem { MealType = MealType.Lunch, Description = "Salad" });
        context.DietPlans.Add(diet);
        context.SaveChanges();
        return (client, appointment.Id);
    }

    private static readonly DateTime Now = DateTime.UtcNow;

    // 16. Three sequential generations on the real database: one row per key.
    [TestMethod]
    public async Task GivenRealDatabase_WhenGeneratedThreeTimes_ThenExactlyOneRowPerKey()
    {
        var (userId, _) = SeedReminderData(Now);

        for (var i = 0; i < 3; i++)
        {
            using var context = NewContext();
            await new NotificationService(context, TimeProvider.System).GenerateDueRemindersAsync(userId, Now);
        }

        using var verify = NewContext();
        var keys = verify.Notifications.Where(n => n.UserId == userId).Select(n => n.ReminderKey).ToList();
        Assert.HasCount(3, keys);   // APPT-24, WORKOUT, MEAL
        Assert.HasCount(3, keys.Distinct().ToList());
    }

    // 17. Two requests at once (separate contexts): no exception, one row per key.
    [TestMethod]
    public async Task GivenTwoConcurrentGenerations_WhenSameUser_ThenNeitherThrowsAndOneRowPerKey()
    {
        var (userId, _) = SeedReminderData(Now);
        using var contextA = NewContext();
        using var contextB = NewContext();

        await Task.WhenAll(
            Task.Run(() => new NotificationService(contextA, TimeProvider.System).GenerateDueRemindersAsync(userId, Now)),
            Task.Run(() => new NotificationService(contextB, TimeProvider.System).GenerateDueRemindersAsync(userId, Now)));

        using var verify = NewContext();
        var keys = verify.Notifications.Where(n => n.UserId == userId).Select(n => n.ReminderKey).ToList();
        Assert.HasCount(3, keys);
        Assert.HasCount(3, keys.Distinct().ToList());
    }
}
