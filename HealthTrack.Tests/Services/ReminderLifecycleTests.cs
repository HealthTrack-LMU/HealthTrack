using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Tests.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Services;

// REQ-FUNC-8.1, 8.3, 6.3: reminders follow the appointment. When it moves, is cancelled or completed,
// its old reminders go (alerts stay) and the change is undone together with them if anything fails.
[TestClass]
[TestCategory("Database")]
public sealed class ReminderLifecycleTests
{
    // Own database per test: users, an appointment 23 hours away and both reminders already generated.
    private sealed class Setup : IDisposable
    {
        private readonly HealthTrackFactory _factory = new();
        private IServiceScope? _scope;

        public ApplicationDbContext Db { get; private set; } = null!;
        public AppointmentService Service { get; private set; } = null!;
        public NotificationService Notes { get; private set; } = null!;
        public string ProviderId { get; private set; } = string.Empty;
        public string ClientId { get; private set; } = string.Empty;
        public int AppointmentId { get; private set; }

        public static async Task<Setup> CreateAsync()
        {
            var s = new Setup();
            s.ProviderId = await s._factory.CreateUserAsync("rl-provider@test.local", "Str0ng!Pass", AppRoles.Trainer);
            s.ClientId = await s._factory.CreateUserAsync("rl-client@test.local", "Str0ng!Pass", AppRoles.Client);
            s._scope = s._factory.Services.CreateScope();
            s.Db = s._scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            s.Service = s._scope.ServiceProvider.GetRequiredService<AppointmentService>();
            s.Notes = s._scope.ServiceProvider.GetRequiredService<NotificationService>();

            var encryption = s._scope.ServiceProvider.GetRequiredService<IEncryptionService>();
            var start = DateTime.UtcNow.AddHours(23);
            var appointment = new Appointment
            {
                ClientId = s.ClientId, ProviderId = s.ProviderId, StartUtc = start, EndUtc = start.AddMinutes(45),
                Status = AppointmentStatus.Approved, ReasonEnc = encryption.Encrypt("Check-in")
            };
            s.Db.Appointments.Add(appointment);
            await s.Db.SaveChangesAsync();
            s.AppointmentId = appointment.Id;

            await s.GenerateAsync(DateTime.UtcNow);
            return s;
        }

        // Runs the generator for both people involved, as their page loads would.
        public async Task GenerateAsync(DateTime nowUtc)
        {
            await Notes.GenerateDueRemindersAsync(ClientId, nowUtc);
            await Notes.GenerateDueRemindersAsync(ProviderId, nowUtc);
        }

        public Task<List<Notification>> RemindersAsync(string userId) =>
            Db.Notifications.AsNoTracking().Where(n => n.UserId == userId && n.ReminderKey != null && n.ReminderKey.StartsWith("APPT-")).ToListAsync();

        public Task<List<Notification>> AlertsAsync(string userId) =>
            Db.Notifications.AsNoTracking().Where(n => n.UserId == userId && n.ReminderKey == null).ToListAsync();

        // Makes saving any NEW notification fail (Id is never negative); existing rows are not re-checked.
        public Task BlockNotificationsAsync() =>
            Db.Database.ExecuteSqlRawAsync("ALTER TABLE [Notifications] WITH NOCHECK ADD CONSTRAINT [CK_Test_NoNotes] CHECK ([Id] < 0)");

        public async Task<Appointment> ReloadAsync() =>
            await Db.Appointments.AsNoTracking().SingleAsync(a => a.Id == AppointmentId);

        public void Dispose()
        {
            _scope?.Dispose();
            _factory.Dispose();
        }
    }

    // 1. Acceptance: moved later, old reminders gone, a fresh 24 h reminder at the new time.
    [TestMethod]
    public async Task GivenReminderExists_WhenProviderMovesTheAppointment_ThenOldRemindersGoAndANewOneComesAtTheNewTime()
    {
        using var s = await Setup.CreateAsync();
        Assert.HasCount(1, await s.RemindersAsync(s.ClientId));
        Assert.HasCount(1, await s.RemindersAsync(s.ProviderId));
        var newLocal = DateTime.Now.Date.AddDays(3).AddHours(10);

        var result = await s.Service.UpdateAsync(s.AppointmentId, s.ProviderId, DateOnly.FromDateTime(newLocal), TimeOnly.FromDateTime(newLocal), null);

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.IsEmpty(await s.RemindersAsync(s.ClientId));
        Assert.IsEmpty(await s.RemindersAsync(s.ProviderId));
        var moved = (await s.AlertsAsync(s.ClientId)).Single();
        StringAssert.Contains(moved.Message.ToLowerInvariant(), "moved");

        var newStart = (await s.ReloadAsync()).StartUtc;
        await s.GenerateAsync(newStart.AddHours(-23));

        var fresh = (await s.RemindersAsync(s.ClientId)).Single();
        Assert.AreEqual($"APPT-24-{s.AppointmentId}", fresh.ReminderKey);
    }

    // 2. Cancelled or completed: the reminders go, the alerts stay.
    [TestMethod]
    [DataRow("ProviderCancels")]
    [DataRow("ClientCancels")]
    [DataRow("ProviderCompletes")]
    public async Task GivenReminderExists_WhenTheAppointmentEnds_ThenRemindersAreRemovedAndTheAlertStays(string how)
    {
        using var s = await Setup.CreateAsync();
        if (how == "ProviderCompletes")
        {
            // Only a started appointment can be completed (D2). The reminders were already generated above.
            var started = DateTime.UtcNow.AddMinutes(-10);
            var saved = await s.Db.Appointments.SingleAsync(a => a.Id == s.AppointmentId);
            saved.StartUtc = started;
            saved.EndUtc = started.AddMinutes(45);
            await s.Db.SaveChangesAsync();
        }

        var result = how switch
        {
            "ProviderCancels" => await s.Service.CancelAsync(s.AppointmentId, s.ProviderId),
            "ClientCancels" => await s.Service.CancelAsClientAsync(s.AppointmentId, s.ClientId),
            _ => await s.Service.CompleteAsync(s.AppointmentId, s.ProviderId)
        };

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.IsEmpty(await s.RemindersAsync(s.ClientId));
        Assert.IsEmpty(await s.RemindersAsync(s.ProviderId));
        var alertOwner = how == "ClientCancels" ? s.ProviderId : s.ClientId;
        Assert.HasCount(1, await s.AlertsAsync(alertOwner));
    }

    // 4. A failing notification undoes the change AND keeps the old reminders (the transaction rolled back).
    [TestMethod]
    [DataRow("Move")]
    [DataRow("Cancel")]
    public async Task GivenNotificationsAreBlocked_WhenProviderChangesTheAppointment_ThenNothingChangesAndRemindersStay(string how)
    {
        using var s = await Setup.CreateAsync();
        var before = await s.ReloadAsync();
        await s.BlockNotificationsAsync();
        var newLocal = DateTime.Now.Date.AddDays(3).AddHours(10);

        var result = how == "Move"
            ? await s.Service.UpdateAsync(s.AppointmentId, s.ProviderId, DateOnly.FromDateTime(newLocal), TimeOnly.FromDateTime(newLocal), null)
            : await s.Service.CancelAsync(s.AppointmentId, s.ProviderId);

        Assert.IsFalse(result.Succeeded);
        var after = await s.ReloadAsync();
        Assert.AreEqual(before.Status, after.Status);
        Assert.AreEqual(before.StartUtc, after.StartUtc);
        Assert.HasCount(1, await s.RemindersAsync(s.ClientId));
        Assert.HasCount(1, await s.RemindersAsync(s.ProviderId));
    }

    // 3. Only that appointment's reminders go: other appointments, alerts and unknown ids are untouched.
    [TestMethod]
    public async Task GivenTwoAppointments_WhenOneIsCleared_ThenOtherRemindersAndAlertsStayAndUnknownIdIsHarmless()
    {
        using var s = await Setup.CreateAsync();
        var start = DateTime.UtcNow.AddHours(22);
        var other = new Appointment
        {
            ClientId = s.ClientId, ProviderId = s.ProviderId, StartUtc = start, EndUtc = start.AddMinutes(45),
            Status = AppointmentStatus.Approved, ReasonEnc = "enc"
        };
        s.Db.Appointments.Add(other);
        await s.Db.SaveChangesAsync();
        await s.GenerateAsync(DateTime.UtcNow);
        await s.Notes.AddAsync(s.ClientId, NotificationType.Alert, "Unrelated alert");
        await s.Notes.AddAsync(s.ClientId, NotificationType.Alert, "Alert about the first one", relatedType: "Appointment", relatedId: s.AppointmentId);

        await s.Notes.ClearAppointmentRemindersAsync(s.AppointmentId);
        await s.Notes.ClearAppointmentRemindersAsync(999_999);

        var left = (await s.RemindersAsync(s.ClientId)).Select(n => n.ReminderKey).ToList();
        CollectionAssert.AreEqual(new[] { $"APPT-24-{other.Id}" }, left);
        Assert.IsFalse((await s.RemindersAsync(s.ProviderId)).Any(n => n.RelatedId == s.AppointmentId));
        Assert.HasCount(2, await s.AlertsAsync(s.ClientId));
    }
}
