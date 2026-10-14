using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Tests.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Tests.Data;

/// <summary>
/// Runs against a throwaway SQL Server LocalDB database (HealthTrack_Tests_&lt;guid&gt;) built with EnsureCreated
/// and dropped afterwards. Marked Inconclusive when LocalDB cannot be reached.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class DatabaseBehaviorTests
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

        _connectionString = $"{Server};Database=HealthTrack_Tests_{Guid.NewGuid():N}";
        _created = true;

        // Not wrapped in the connectivity check on purpose: a schema error here is a real failure.
        using var context = NewContext();
        context.Database.EnsureCreated();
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

    private static ApplicationUser NewUser(string name)
    {
        var user = TestData.ValidUser();
        user.UserName = name;
        user.Email = $"{name}@example.com";
        return user;
    }

    private static Notification NewNotification(string userId, string? reminderKey) => new()
    {
        UserId = userId,
        Type = NotificationType.AppointmentReminder,
        Message = "Reminder",
        ReminderKey = reminderKey
    };

    // 1. Key acceptance test: the same reminder for the same user is blocked by the unique index.
    [TestMethod]
    public void Notification_DuplicateUserAndReminderKey_ThrowsDbUpdateException()
    {
        var user = NewUser("dup");
        using (var setup = NewContext())
        {
            setup.Users.Add(user);
            setup.Notifications.Add(NewNotification(user.Id, "APPT-24-5"));
            setup.SaveChanges();
        }

        using var context = NewContext();
        context.Notifications.Add(NewNotification(user.Id, "APPT-24-5"));

        Assert.ThrowsExactly<DbUpdateException>(() => context.SaveChanges());
    }

    // 2. Alerts have a null ReminderKey and must not collide with each other.
    [TestMethod]
    public void Notification_TwoNullReminderKeysForSameUser_BothSave()
    {
        var user = NewUser("alerts");
        using (var context = NewContext())
        {
            context.Users.Add(user);
            context.Notifications.Add(NewNotification(user.Id, null));
            context.Notifications.Add(NewNotification(user.Id, null));
            context.SaveChanges();
        }

        using var verify = NewContext();
        Assert.AreEqual(2, verify.Notifications.Count(n => n.UserId == user.Id));
    }

    // 3. The key is unique per user, not globally.
    [TestMethod]
    public void Notification_SameReminderKeyForDifferentUsers_BothSave()
    {
        var first = NewUser("first");
        var second = NewUser("second");
        using (var context = NewContext())
        {
            context.Users.AddRange(first, second);
            context.Notifications.Add(NewNotification(first.Id, "APPT-24-5"));
            context.Notifications.Add(NewNotification(second.Id, "APPT-24-5"));
            context.SaveChanges();
        }

        using var verify = NewContext();
        Assert.AreEqual(2, verify.Notifications.Count(n => n.ReminderKey == "APPT-24-5"));
    }

    // 4. A deactivated user must be stored as false, not replaced by the column default (REQ-FUNC-4.3).
    [TestMethod]
    public void User_SavedWithIsActiveFalse_ReadsBackAsFalse()
    {
        var user = NewUser("inactive");
        user.IsActive = false;
        using (var context = NewContext())
        {
            context.Users.Add(user);
            context.SaveChanges();
        }

        using var verify = NewContext();
        Assert.IsFalse(verify.Users.Single(u => u.Id == user.Id).IsActive);
    }

    // 5. Deleting a plan removes its items but keeps the client's logged history.
    [TestMethod]
    public void DeletingWorkoutPlan_DeletesItems_AndNullsLogReference()
    {
        var trainer = NewUser("trainer");
        var client = NewUser("client");
        var plan = TestData.ValidWorkoutPlan();
        plan.TrainerId = trainer.Id;
        plan.ClientId = client.Id;
        plan.Items.Add(new WorkoutPlanItem { ExerciseName = "Squat", DayOfWeek = DayOfWeek.Monday });

        int logId;
        using (var setup = NewContext())
        {
            setup.Users.AddRange(trainer, client);
            setup.WorkoutPlans.Add(plan);
            setup.SaveChanges();

            var log = TestData.ValidWorkoutLog();
            log.ClientId = client.Id;
            log.WorkoutPlanItemId = plan.Items.Single().Id;
            setup.WorkoutLogs.Add(log);
            setup.SaveChanges();
            logId = log.Id;
        }

        using (var context = NewContext())
        {
            // Only the plan and its items are loaded; the database itself must apply SetNull to the log.
            var loaded = context.WorkoutPlans.Include(p => p.Items).Single(p => p.Id == plan.Id);
            context.WorkoutPlans.Remove(loaded);
            context.SaveChanges();
        }

        using var verify = NewContext();
        Assert.AreEqual(0, verify.WorkoutPlanItems.Count());
        var remaining = verify.WorkoutLogs.Single(l => l.Id == logId);
        Assert.IsNull(remaining.WorkoutPlanItemId);
    }

    // 6. Users are deactivated, never deleted (BR-09): the FK must block the delete.
    [TestMethod]
    public void DeletingUserWithWorkoutPlan_ThrowsDbUpdateException()
    {
        var trainer = NewUser("trainer2");
        var client = NewUser("client2");
        var plan = TestData.ValidWorkoutPlan();
        plan.TrainerId = trainer.Id;
        plan.ClientId = client.Id;
        using (var setup = NewContext())
        {
            setup.Users.AddRange(trainer, client);
            setup.WorkoutPlans.Add(plan);
            setup.SaveChanges();
        }

        using var context = NewContext();
        context.Users.Remove(context.Users.Single(u => u.Id == trainer.Id));

        Assert.ThrowsExactly<DbUpdateException>(() => context.SaveChanges());
    }
}
