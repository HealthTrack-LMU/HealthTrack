using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Tests.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Services;

// REQ-FUNC-6.7 and 8.2, Gherkin:
//   Given a Trainer approves a request
//   When the change is saved
//   Then the Client receives an appointment approved notification
// Every change notifies the party who did NOT act. A refused change notifies nobody.
// The change and its notification are saved together: if one fails, both are undone.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentNotificationTests
{
    private const int Day = 1440;

    // Gives each test its own database, a provider, a client and a service.
    private sealed class Setup : IDisposable
    {
        private readonly HealthTrackFactory _factory = new();
        private IServiceScope? _scope;

        public ApplicationDbContext Db { get; private set; } = null!;
        public AppointmentService Service { get; private set; } = null!;
        public string ProviderId { get; private set; } = string.Empty;
        public string ClientId { get; private set; } = string.Empty;

        public static async Task<Setup> CreateAsync()
        {
            var s = new Setup();
            s.ProviderId = await s._factory.CreateUserAsync("an-provider@test.local", "Str0ng!Pass", AppRoles.Trainer);
            s.ClientId = await s._factory.CreateUserAsync("an-client@test.local", "Str0ng!Pass", AppRoles.Client);

            s._scope = s._factory.Services.CreateScope();
            s.Db = s._scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            s.Service = s._scope.ServiceProvider.GetRequiredService<AppointmentService>();
            return s;
        }

        // Saves a 45 minute appointment that starts the given minutes from now.
        public async Task<int> AddAsync(AppointmentStatus status, int minutesFromNow)
        {
            var encryption = _scope!.ServiceProvider.GetRequiredService<IEncryptionService>();
            var start = DateTime.UtcNow.AddMinutes(minutesFromNow);
            var appointment = new Appointment
            {
                ClientId = ClientId, ProviderId = ProviderId,
                StartUtc = start, EndUtc = start.AddMinutes(45),
                Status = status, ReasonEnc = encryption.Encrypt("Check-in")
            };
            Db.Appointments.Add(appointment);
            await Db.SaveChangesAsync();
            return appointment.Id;
        }

        // The notifications this user has received (read fresh from the database).
        public Task<List<Notification>> NotesForAsync(string userId) =>
            Db.Notifications.AsNoTracking().Where(n => n.UserId == userId).ToListAsync();

        // Makes saving any notification fail (Id is never negative), to prove the change is undone with it.
        public Task BlockNotificationsAsync() =>
            Db.Database.ExecuteSqlRawAsync("ALTER TABLE [Notifications] WITH NOCHECK ADD CONSTRAINT [CK_Test_NoNotes] CHECK ([Id] < 0)");

        // The saved status and start, read fresh from the database.
        public async Task<AppointmentStatus> StatusOfAsync(int id) =>
            (await Db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id)).Status;

        public async Task<DateTime> StartOfAsync(int id) =>
            (await Db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id)).StartUtc;

        public void Dispose()
        {
            _scope?.Dispose();
            _factory.Dispose();
        }
    }

    // ---- Provider acts, the Client is told ----

    // The Gherkin case. The provider, who acted, is not notified. The reason is never put in the message.
    [TestMethod]
    public async Task GivenProviderApproves_WhenSaved_ThenTheClientIsToldItWasApproved()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Pending, Day);

        await s.Service.ApproveAsync(id, s.ProviderId);

        var note = (await s.NotesForAsync(s.ClientId)).Single();
        Assert.AreEqual(NotificationType.Alert, note.Type);
        StringAssert.Contains(note.Message.ToLowerInvariant(), "approved");
        Assert.IsFalse(note.Message.Contains("Check-in"));
        Assert.IsEmpty(await s.NotesForAsync(s.ProviderId));
    }

    [TestMethod]
    public async Task GivenProviderRejects_WhenSaved_ThenTheClientIsToldItWasRejected()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Pending, Day);

        await s.Service.RejectAsync(id, s.ProviderId);

        var note = (await s.NotesForAsync(s.ClientId)).Single();
        StringAssert.Contains(note.Message.ToLowerInvariant(), "rejected");
        Assert.IsEmpty(await s.NotesForAsync(s.ProviderId));
    }

    [TestMethod]
    public async Task GivenProviderCancels_WhenSaved_ThenTheClientIsToldItWasCancelled()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Approved, Day);

        await s.Service.CancelAsync(id, s.ProviderId);

        var note = (await s.NotesForAsync(s.ClientId)).Single();
        StringAssert.Contains(note.Message.ToLowerInvariant(), "cancelled");
        Assert.IsEmpty(await s.NotesForAsync(s.ProviderId));
    }

    [TestMethod]
    public async Task GivenProviderCompletes_WhenSaved_ThenTheClientIsToldItWasCompleted()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Approved, -10);   // started, so it can be completed (D2)

        await s.Service.CompleteAsync(id, s.ProviderId);

        var note = (await s.NotesForAsync(s.ClientId)).Single();
        StringAssert.Contains(note.Message.ToLowerInvariant(), "completed");
        Assert.IsEmpty(await s.NotesForAsync(s.ProviderId));
    }

    // The message says the new date and time.
    [TestMethod]
    public async Task GivenProviderMovesIt_WhenSaved_ThenTheClientIsToldTheNewTime()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Approved, Day);
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(3));

        await s.Service.UpdateAsync(id, s.ProviderId, date, new TimeOnly(14, 0), null);

        var note = (await s.NotesForAsync(s.ClientId)).Single();
        StringAssert.Contains(note.Message.ToLowerInvariant(), "moved");
        StringAssert.Contains(note.Message, date.ToString("dd MMM yyyy"));
        StringAssert.Contains(note.Message, "14:00");
        Assert.IsEmpty(await s.NotesForAsync(s.ProviderId));
    }

    // ---- Client acts, the provider is told ----

    [TestMethod]
    public async Task GivenClientCancels_WhenSaved_ThenTheProviderIsToldItWasCancelled()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Approved, Day);

        await s.Service.CancelAsClientAsync(id, s.ClientId);

        var note = (await s.NotesForAsync(s.ProviderId)).Single();
        Assert.AreEqual(NotificationType.Alert, note.Type);
        StringAssert.Contains(note.Message.ToLowerInvariant(), "cancelled");
        Assert.IsEmpty(await s.NotesForAsync(s.ClientId));
    }

    // ---- A refused change tells nobody ----

    [TestMethod]
    public async Task GivenChangesAreRefused_WhenTried_ThenNobodyIsNotified()
    {
        using var s = await Setup.CreateAsync();
        // An Approved 10:00 slot, and a Pending one that overlaps it (cannot be approved).
        await s.AddAsync(AppointmentStatus.Approved, Day);
        var overlapping = await s.AddAsync(AppointmentStatus.Pending, Day + 30);
        var soon = await s.AddAsync(AppointmentStatus.Approved, 90);
        var rejected = await s.AddAsync(AppointmentStatus.Rejected, 3 * Day);

        await s.Service.ApproveAsync(overlapping, s.ProviderId);          // time conflict
        await s.Service.CancelAsClientAsync(soon, s.ClientId);             // less than 2 hours left
        await s.Service.ApproveAsync(rejected, s.ProviderId);              // not allowed from Rejected
        await s.Service.ApproveAsync(overlapping, s.ClientId);             // the Client is not the provider

        Assert.IsEmpty(await s.NotesForAsync(s.ClientId));
        Assert.IsEmpty(await s.NotesForAsync(s.ProviderId));
    }

    // ---- The change and its notification are saved together ----
    // If the notification cannot be saved, the change is undone and the user is told it failed.

    [TestMethod]
    public async Task GivenNotificationFails_WhenProviderApproves_ThenTheApprovalIsUndone()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Pending, Day);
        await s.BlockNotificationsAsync();

        var result = await s.Service.ApproveAsync(id, s.ProviderId);

        Assert.AreEqual(TransitionOutcome.InvalidChange, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Pending, await s.StatusOfAsync(id));
    }

    // Reject, Cancel and Complete share one code path, so Reject covers all three.
    [TestMethod]
    public async Task GivenNotificationFails_WhenProviderRejects_ThenTheRejectionIsUndone()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Pending, Day);
        await s.BlockNotificationsAsync();

        var result = await s.Service.RejectAsync(id, s.ProviderId);

        Assert.AreEqual(TransitionOutcome.InvalidChange, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Pending, await s.StatusOfAsync(id));
    }

    [TestMethod]
    public async Task GivenNotificationFails_WhenClientCancels_ThenTheCancellationIsUndone()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Approved, Day);
        await s.BlockNotificationsAsync();

        var result = await s.Service.CancelAsClientAsync(id, s.ClientId);

        Assert.AreEqual(TransitionOutcome.InvalidChange, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Approved, await s.StatusOfAsync(id));
    }

    [TestMethod]
    public async Task GivenNotificationFails_WhenProviderMovesIt_ThenTheOldTimeIsKept()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Approved, Day);
        var before = await s.StartOfAsync(id);
        await s.BlockNotificationsAsync();

        var result = await s.Service.UpdateAsync(
            id, s.ProviderId, DateOnly.FromDateTime(DateTime.Today.AddDays(3)), new TimeOnly(14, 0), null);

        Assert.AreEqual(TransitionOutcome.InvalidChange, result.Outcome);
        Assert.AreEqual(before, await s.StartOfAsync(id));
    }
}