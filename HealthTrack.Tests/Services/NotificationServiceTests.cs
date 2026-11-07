using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Tests.Services;

// REQ-FUNC-8.3 and 8.4, Appendix B.5 and C.4. In-memory provider: the unique index is proved in NotificationDatabaseTests.
[TestClass]
public sealed class NotificationServiceTests
{
    private const string Alice = "user-alice";
    private const string Bob = "user-bob";

    private static ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("HealthTrack_NotificationTests_" + Guid.NewGuid()).Options);

    // Acceptance: Given a reminder with key APPT-24-5 exists, When Add is called again, Then no second row is created.
    [TestMethod]
    public async Task GivenReminderWithKeyExists_WhenAddedAgainWithSameKey_ThenResultIsDuplicateAndOneRowRemains()
    {
        using var context = NewContext();
        var service = new NotificationService(context);

        var first = await service.AddAsync(Alice, NotificationType.AppointmentReminder, "Reminder 1", "APPT-24-5");
        var second = await service.AddAsync(Alice, NotificationType.AppointmentReminder, "Reminder 2", "APPT-24-5");

        Assert.AreEqual(AddResult.Created, first);
        Assert.AreEqual(AddResult.Duplicate, second);
        Assert.AreEqual(1, await context.Notifications.CountAsync(n => n.ReminderKey == "APPT-24-5"));
    }

    // Appendix B.5: the item a notification is about.
    [TestMethod]
    public async Task GivenRelatedTypeAndId_WhenAdded_ThenBothAreStored()
    {
        using var context = NewContext();
        var service = new NotificationService(context);

        await service.AddAsync(Alice, NotificationType.Alert, "Moved", relatedType: "Appointment", relatedId: 42);

        var stored = await context.Notifications.SingleAsync();
        Assert.AreEqual("Appointment", stored.RelatedType);
        Assert.AreEqual(42, stored.RelatedId);
    }

    // Alerts (null key) never get Duplicate.
    [TestMethod]
    public async Task GivenTwoAlertsWithNullKey_WhenAdded_ThenNeitherResultIsDuplicate()
    {
        using var context = NewContext();
        var service = new NotificationService(context);

        Assert.AreEqual(AddResult.Created, await service.AddAsync(Alice, NotificationType.Alert, "Same"));
        Assert.AreEqual(AddResult.Created, await service.AddAsync(Alice, NotificationType.Alert, "Same"));
    }

    // Gherkin: Given the same key for two different users, Then two rows exist.
    [TestMethod]
    public async Task GivenSameKeyForTwoUsers_WhenAdded_ThenTwoRowsAreCreated()
    {
        using var context = NewContext();
        var service = new NotificationService(context);

        await service.AddAsync(Alice, NotificationType.AppointmentReminder, "A", "APPT-24-5");
        await service.AddAsync(Bob, NotificationType.AppointmentReminder, "B", "APPT-24-5");

        Assert.AreEqual(2, await context.Notifications.CountAsync(n => n.ReminderKey == "APPT-24-5"));
    }

    // Alerts have no key and are never treated as duplicates.
    [TestMethod]
    public async Task GivenTwoAlertsWithNullKey_WhenAdded_ThenBothRowsAreCreated()
    {
        using var context = NewContext();
        var service = new NotificationService(context);

        await service.AddAsync(Alice, NotificationType.Alert, "First");
        await service.AddAsync(Alice, NotificationType.Alert, "First");

        Assert.AreEqual(2, await context.Notifications.CountAsync(n => n.UserId == Alice));
    }

    // Notification.Message is StringLength(300).
    [TestMethod]
    public async Task GivenMessageOver300Characters_WhenAdded_ThenItIsStoredTruncatedTo300()
    {
        using var context = NewContext();
        var service = new NotificationService(context);

        await service.AddAsync(Alice, NotificationType.Alert, new string('x', 400));

        var stored = await context.Notifications.SingleAsync();
        Assert.AreEqual(300, stored.Message.Length);
    }

    [TestMethod]
    public async Task GivenAWorkoutPlanAlert_WhenAdded_ThenTheClientNotificationHasNoReminderKey()
    {
        using var context = NewContext();
        var service = new NotificationService(context);
        const string message = "Your trainer has assigned a new workout plan.";

        await service.AddAsync(Alice, NotificationType.Alert, message);

        var notification = await context.Notifications.SingleAsync(n => n.UserId == Alice);
        Assert.AreEqual(message, notification.Message);
        Assert.IsNull(notification.ReminderKey);
    }

    // Ownership: another user's id must not change the row (BR-02).
    [TestMethod]
    public async Task GivenAnotherUsersId_WhenMarkRead_ThenNothingChangesAndUnreadCountStays()
    {
        using var context = NewContext();
        var service = new NotificationService(context);
        var note = new Notification { UserId = Alice, Message = "Hi", IsRead = false };
        context.Notifications.Add(note);
        await context.SaveChangesAsync();

        await service.MarkReadAsync(note.Id, Bob);

        Assert.IsFalse((await context.Notifications.SingleAsync()).IsRead);
        Assert.AreEqual(1, await service.UnreadCountAsync(Alice));
    }

    [TestMethod]
    public async Task GivenTheOwnersId_WhenMarkRead_ThenOnlyThatRowIsRead()
    {
        using var context = NewContext();
        var service = new NotificationService(context);
        var first = new Notification { UserId = Alice, Message = "1", IsRead = false };
        var second = new Notification { UserId = Alice, Message = "2", IsRead = false };
        context.Notifications.AddRange(first, second);
        await context.SaveChangesAsync();

        await service.MarkReadAsync(first.Id, Alice);

        Assert.AreEqual(1, await service.UnreadCountAsync(Alice));
    }

    [TestMethod]
    public async Task GivenUnreadNotifications_WhenMarkAllRead_ThenOwnerCountIsZeroAndOthersAreUntouched()
    {
        using var context = NewContext();
        var service = new NotificationService(context);
        context.Notifications.AddRange(
            new Notification { UserId = Alice, Message = "1", IsRead = false },
            new Notification { UserId = Alice, Message = "2", IsRead = false },
            new Notification { UserId = Bob, Message = "3", IsRead = false });
        await context.SaveChangesAsync();

        await service.MarkAllReadAsync(Alice);

        Assert.AreEqual(0, await service.UnreadCountAsync(Alice));
        Assert.AreEqual(1, await service.UnreadCountAsync(Bob));
    }

    [TestMethod]
    public async Task GivenReadAndUnreadRowsOfTwoUsers_WhenCounted_ThenOnlyTheUsersUnreadRowsCount()
    {
        using var context = NewContext();
        var service = new NotificationService(context);
        context.Notifications.AddRange(
            new Notification { UserId = Alice, Message = "1", IsRead = false },
            new Notification { UserId = Alice, Message = "2", IsRead = true },
            new Notification { UserId = Alice, Message = "3", IsRead = false },
            new Notification { UserId = Bob, Message = "4", IsRead = false });
        await context.SaveChangesAsync();

        Assert.AreEqual(2, await service.UnreadCountAsync(Alice));
    }

    // REQ-FUNC-8.1 and 8.3: three generations make one reminder, typed AppointmentReminder (not the enum default).
    [TestMethod]
    public async Task GivenApprovedAppointment23HoursAway_WhenGeneratedThreeTimes_ThenOneAppointmentReminderExists()
    {
        using var context = NewContext();
        var service = new NotificationService(context);
        var now = DateTime.UtcNow;
        context.Users.Add(new ApplicationUser { Id = Alice, UserName = Alice, FullName = Alice });   // flags default to on
        context.Appointments.Add(new Appointment
        {
            Id = 10, ClientId = Alice, StartUtc = now.AddHours(23), Status = AppointmentStatus.Approved
        });
        await context.SaveChangesAsync();

        await service.GenerateDueRemindersAsync(Alice, now);
        await service.GenerateDueRemindersAsync(Alice, now);
        await service.GenerateDueRemindersAsync(Alice, now);

        var rows = await context.Notifications.Where(n => n.ReminderKey == "APPT-24-10").ToListAsync();
        Assert.HasCount(1, rows);
        Assert.AreEqual(NotificationType.AppointmentReminder, rows[0].Type);
        Assert.AreEqual("Appointment", rows[0].RelatedType);
        Assert.AreEqual(10, rows[0].RelatedId);
    }
}
