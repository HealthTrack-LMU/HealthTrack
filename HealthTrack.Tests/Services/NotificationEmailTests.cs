using System.Diagnostics;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Tests.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HealthTrack.Tests.Services;

// REQ-FUNC-8.6, SRS 4.3: an optional email copy of newly created appointment reminders.
[TestClass]
public sealed class NotificationEmailTests
{
    private const string UserId = "mail-user";
    private const string Address = "mail.user@example.test";
    private static readonly DateTime Now = new(2026, 11, 10, 10, 0, 0, DateTimeKind.Utc);

    public enum Mode { Record, Throw, ReturnFalse }

    // Records every call; can be told to throw or to report failure.
    private sealed class RecordingSender(Mode mode = Mode.Record) : IEmailSender
    {
        public List<(string To, string Subject, string Body)> Sent { get; } = [];

        public Task<bool> SendAsync(string toAddress, string subject, string body)
        {
            Sent.Add((toAddress, subject, body));
            return mode switch
            {
                Mode.Throw => throw new InvalidOperationException("smtp down"),
                Mode.ReturnFalse => Task.FromResult(false),
                _ => Task.FromResult(true)
            };
        }
    }

    private static ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("HealthTrack_EmailTests_" + Guid.NewGuid()).Options);

    private static NotificationService ServiceFor(ApplicationDbContext db, IEmailSender sender) =>
        new(db, new FixedClock(Now), null, sender);

    private static async Task SeedUserAsync(ApplicationDbContext db, string? email = Address, bool appointment = true)
    {
        db.Users.Add(new ApplicationUser { Id = UserId, UserName = UserId, FullName = UserId, Email = email, AppointmentReminders = appointment });
        await db.SaveChangesAsync();
    }

    private static async Task AddAppointmentAsync(ApplicationDbContext db)
    {
        db.Appointments.Add(new Appointment
        {
            ClientId = UserId, ProviderId = "other", StartUtc = Now.AddHours(23), EndUtc = Now.AddHours(24), Status = AppointmentStatus.Approved
        });
        await db.SaveChangesAsync();
    }

    // 7. Only a newly created appointment reminder is emailed, once, with the reminder text as body.
    [TestMethod]
    public async Task GivenNewAppointmentReminder_WhenGenerated_ThenOneEmailWithTheReminderMessage()
    {
        using var db = NewContext();
        await SeedUserAsync(db);
        await AddAppointmentAsync(db);
        var sender = new RecordingSender();
        var service = ServiceFor(db, sender);

        await service.GenerateDueRemindersAsync(UserId, Now);
        await service.GenerateDueRemindersAsync(UserId, Now);   // duplicates send nothing

        var mail = sender.Sent.Single();
        Assert.AreEqual(Address, mail.To);
        Assert.AreEqual("Appointment Reminder", mail.Subject);
        Assert.AreEqual((await db.Notifications.SingleAsync()).Message, mail.Body);
    }

    [TestMethod]
    public async Task GivenWorkoutMealAndAlerts_WhenCreated_ThenNoEmailIsSent()
    {
        using var db = NewContext();
        await SeedUserAsync(db);
        var today = DateOnly.FromDateTime(Now);
        var workout = new WorkoutPlan { ClientId = UserId, TrainerId = "t", Title = "W", StartDate = today, EndDate = today.AddDays(5) };
        workout.Items.Add(new WorkoutPlanItem { DayOfWeek = today.DayOfWeek, ExerciseName = "Squats" });
        var diet = new DietPlan { ClientId = UserId, TrainerId = "t", Title = "D", DailyCalorieTarget = 2000, StartDate = today, EndDate = today.AddDays(5) };
        diet.Items.Add(new DietPlanItem { MealType = MealType.Lunch, Description = "Salad" });
        db.AddRange(workout, diet);
        await db.SaveChangesAsync();
        var sender = new RecordingSender();
        var service = ServiceFor(db, sender);

        await service.GenerateDueRemindersAsync(UserId, Now);
        await service.AddAsync(UserId, NotificationType.Alert, "A plan was updated.");

        Assert.AreEqual(2, await db.Notifications.CountAsync(n => n.Type != NotificationType.Alert));
        Assert.IsEmpty(sender.Sent);
    }

    [TestMethod]
    public async Task GivenAppointmentRemindersOff_WhenGenerated_ThenNoReminderAndNoEmail()
    {
        using var db = NewContext();
        await SeedUserAsync(db, appointment: false);
        await AddAppointmentAsync(db);
        var sender = new RecordingSender();

        await ServiceFor(db, sender).GenerateDueRemindersAsync(UserId, Now);

        Assert.AreEqual(0, await db.Notifications.CountAsync());
        Assert.IsEmpty(sender.Sent);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    public async Task GivenUserWithoutEmailAddress_WhenGenerated_ThenReminderExistsButNoEmailIsSent(string? email)
    {
        using var db = NewContext();
        await SeedUserAsync(db, email);
        await AddAppointmentAsync(db);
        var sender = new RecordingSender();

        await ServiceFor(db, sender).GenerateDueRemindersAsync(UserId, Now);

        Assert.AreEqual(1, await db.Notifications.CountAsync());
        Assert.IsEmpty(sender.Sent);
    }

    [TestMethod]
    public async Task GivenNoSenderRegistered_WhenGenerated_ThenOnlyTheInAppReminderIsCreated()
    {
        using var db = NewContext();
        await SeedUserAsync(db);
        await AddAppointmentAsync(db);

        await new NotificationService(db, new FixedClock(Now)).GenerateDueRemindersAsync(UserId, Now);

        Assert.AreEqual(1, await db.Notifications.CountAsync());
    }

    // 8. A failing sender never breaks the in-app reminder.
    [TestMethod]
    [DataRow(Mode.Throw)]
    [DataRow(Mode.ReturnFalse)]
    public async Task GivenFailingSender_WhenGenerated_ThenTheInAppReminderStillExistsAndNothingThrows(Mode mode)
    {
        using var db = NewContext();
        await SeedUserAsync(db);
        await AddAppointmentAsync(db);

        await ServiceFor(db, new RecordingSender(mode)).GenerateDueRemindersAsync(UserId, Now);

        Assert.AreEqual(1, await db.Notifications.CountAsync());
    }

    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private static SmtpEmailSender SenderFor(IConfiguration config, TestLoggerProvider logs) =>
        new(config, LoggerFactory.Create(b => b.AddProvider(logs)).CreateLogger<SmtpEmailSender>());

    // 9. No host: in-app only, no network.
    [TestMethod]
    public async Task GivenNoSmtpHost_WhenSending_ThenFalseWithoutThrowing()
    {
        var logs = new TestLoggerProvider();

        Assert.IsFalse(await SenderFor(Config(), logs).SendAsync(Address, "s", "b"));
        Assert.IsFalse(await SenderFor(Config(("Smtp:Host", "")), logs).SendAsync(Address, "s", "b"));
        Assert.IsFalse(await SenderFor(Config(("Smtp:Host", "  ")), logs).SendAsync(Address, "s", "b"));
    }

    // An unreachable server returns false quickly, never throws, and the log has no address or password.
    [TestMethod]
    public async Task GivenUnreachableServer_WhenSending_ThenFalseWithinTimeoutAndLogsHaveNoSecrets()
    {
        var logs = new TestLoggerProvider();
        var sender = SenderFor(Config(("Smtp:Host", "127.0.0.1"), ("Smtp:Port", "1"), ("Smtp:User", "mailuser"),
            ("Smtp:Password", "S3cretPassw0rd"), ("Smtp:EnableSsl", "false")), logs);

        var clock = Stopwatch.StartNew();
        var sent = await sender.SendAsync(Address, "Subject-XYZ", "Body-XYZ");
        clock.Stop();

        Assert.IsFalse(sent);
        Assert.IsLessThan(15_000, clock.ElapsedMilliseconds);
        var text = string.Join("\n", logs.Entries.Select(e => e.Message + e.Exception));
        Assert.DoesNotContain(Address, text);
        Assert.DoesNotContain("S3cretPassw0rd", text);
        Assert.DoesNotContain("Subject-XYZ", text);
        Assert.DoesNotContain("Body-XYZ", text);
    }
}
