using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Tests.Web;
using HealthTrack.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Services;

// REQ-FUNC-6.6: a Client sees their own appointments as Upcoming and Past, each with a status.
// Upcoming = Pending or Approved and not finished yet, soonest first. Past = everything else, newest first.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentListTests
{
    // Gives each test its own database, a provider, two clients and a service.
    private sealed class Setup : IDisposable
    {
        private readonly HealthTrackFactory _factory = new();
        private IServiceScope? _scope;

        public ApplicationDbContext Db { get; private set; } = null!;
        public AppointmentService Service { get; private set; } = null!;
        public string ProviderId { get; private set; } = string.Empty;
        public string ClientId { get; private set; } = string.Empty;
        public string OtherClientId { get; private set; } = string.Empty;

        public static async Task<Setup> CreateAsync()
        {
            var s = new Setup();
            s.ProviderId = await s._factory.CreateUserAsync("al-provider@test.local", "Str0ng!Pass", AppRoles.Trainer);
            s.ClientId = await s._factory.CreateUserAsync("al-client@test.local", "Str0ng!Pass", AppRoles.Client);
            s.OtherClientId = await s._factory.CreateUserAsync("al-other@test.local", "Str0ng!Pass", AppRoles.Client);

            s._scope = s._factory.Services.CreateScope();
            s.Db = s._scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            s.Service = s._scope.ServiceProvider.GetRequiredService<AppointmentService>();
            return s;
        }

        // Saves an appointment that starts the given minutes from now (negative means in the past).
        public async Task<int> AddAsync(AppointmentStatus status, int minutesFromNow,
            string? clientId = null, int durationMinutes = 45, string? note = null)
        {
            var encryption = _scope!.ServiceProvider.GetRequiredService<IEncryptionService>();
            var start = DateTime.UtcNow.AddMinutes(minutesFromNow);
            var appointment = new Appointment
            {
                ClientId = clientId ?? ClientId, ProviderId = ProviderId,
                StartUtc = start, EndUtc = start.AddMinutes(durationMinutes),
                Status = status, ReasonEnc = encryption.Encrypt("Check-in")!, ProviderNote = note
            };
            Db.Appointments.Add(appointment);
            await Db.SaveChangesAsync();
            return appointment.Id;
        }

        public void Dispose()
        {
            _scope?.Dispose();
            _factory.Dispose();
        }
    }

    private const int Day = 1440;

    private static int[] Ids(IEnumerable<ClientAppointmentRow> rows) => rows.Select(r => r.Id).ToArray();

    // ---- Which list ----

    // Pending and Approved that are still ahead are Upcoming. Everything else is Past.
    [TestMethod]
    public async Task GivenAppointmentsInEveryState_WhenListed_ThenTheyAreSplitIntoUpcomingAndPast()
    {
        using var s = await Setup.CreateAsync();
        var pending = await s.AddAsync(AppointmentStatus.Pending, Day);
        var approved = await s.AddAsync(AppointmentStatus.Approved, 2 * Day);
        var rejected = await s.AddAsync(AppointmentStatus.Rejected, Day);
        var cancelled = await s.AddAsync(AppointmentStatus.Cancelled, Day);
        var completed = await s.AddAsync(AppointmentStatus.Completed, -Day);
        var approvedPast = await s.AddAsync(AppointmentStatus.Approved, -2 * Day);
        var pendingExpired = await s.AddAsync(AppointmentStatus.Pending, -Day);

        var lists = await s.Service.GetClientAppointmentsAsync(s.ClientId);

        CollectionAssert.AreEquivalent(new[] { pending, approved }, Ids(lists.Upcoming));
        CollectionAssert.AreEquivalent(
            new[] { rejected, cancelled, completed, approvedPast, pendingExpired }, Ids(lists.Past));
    }

    // A session that is happening right now has not finished, so it is still Upcoming.
    [TestMethod]
    public async Task GivenAppointmentInProgress_WhenListed_ThenItIsUpcoming()
    {
        using var s = await Setup.CreateAsync();
        var inProgress = await s.AddAsync(AppointmentStatus.Approved, -10);

        var lists = await s.Service.GetClientAppointmentsAsync(s.ClientId);

        CollectionAssert.AreEqual(new[] { inProgress }, Ids(lists.Upcoming));
        Assert.IsEmpty(lists.Past);
    }

    // ---- Own appointments only ----

    [TestMethod]
    public async Task GivenAnotherClientsAppointments_WhenListed_ThenTheyAreNotShown()
    {
        using var s = await Setup.CreateAsync();
        var mine = await s.AddAsync(AppointmentStatus.Approved, Day);
        await s.AddAsync(AppointmentStatus.Approved, Day, s.OtherClientId);
        await s.AddAsync(AppointmentStatus.Completed, -Day, s.OtherClientId);

        var lists = await s.Service.GetClientAppointmentsAsync(s.ClientId);

        CollectionAssert.AreEqual(new[] { mine }, Ids(lists.Upcoming));
        Assert.IsEmpty(lists.Past);
    }

    // ---- Order ----

    // Added in the wrong order on purpose: Upcoming must come back soonest first.
    [TestMethod]
    public async Task GivenSeveralUpcoming_WhenListed_ThenSoonestIsFirst()
    {
        using var s = await Setup.CreateAsync();
        var later = await s.AddAsync(AppointmentStatus.Approved, 3 * Day);
        var sooner = await s.AddAsync(AppointmentStatus.Pending, Day);
        var middle = await s.AddAsync(AppointmentStatus.Approved, 2 * Day);

        var lists = await s.Service.GetClientAppointmentsAsync(s.ClientId);

        CollectionAssert.AreEqual(new[] { sooner, middle, later }, Ids(lists.Upcoming));
    }

    // Past must come back newest first.
    [TestMethod]
    public async Task GivenSeveralPast_WhenListed_ThenNewestIsFirst()
    {
        using var s = await Setup.CreateAsync();
        var oldest = await s.AddAsync(AppointmentStatus.Completed, -3 * Day);
        var newest = await s.AddAsync(AppointmentStatus.Completed, -Day);
        var middle = await s.AddAsync(AppointmentStatus.Cancelled, -2 * Day);

        var lists = await s.Service.GetClientAppointmentsAsync(s.ClientId);

        CollectionAssert.AreEqual(new[] { newest, middle, oldest }, Ids(lists.Past));
    }

    // ---- What a row shows ----

    // The time is shown in local time, with the length in minutes, the status and the provider's name.
    [TestMethod]
    public async Task GivenAppointment_WhenListed_ThenTheRowShowsLocalTimeLengthStatusAndProvider()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Approved, Day, durationMinutes: 30);
        var saved = await s.Db.Appointments.FindAsync(id);

        var row = (await s.Service.GetClientAppointmentsAsync(s.ClientId)).Upcoming.Single();

        Assert.AreEqual(DateTime.SpecifyKind(saved!.StartUtc, DateTimeKind.Utc).ToLocalTime(), row.StartLocal);
        Assert.AreEqual(30, row.DurationMinutes);
        Assert.AreEqual(AppointmentStatus.Approved, row.Status);
        Assert.IsFalse(string.IsNullOrWhiteSpace(row.ProviderName));
    }

    // ---- Provider note ----

    // The Client sees the provider's note on Upcoming and Past rows (null when there is none).
    [TestMethod]
    public async Task GivenProviderNotes_WhenListed_ThenRowsCarryTheNoteOrNull()
    {
        using var s = await Setup.CreateAsync();
        var upNoted = await s.AddAsync(AppointmentStatus.Approved, Day, note: "Bring water");
        var upPlain = await s.AddAsync(AppointmentStatus.Pending, 2 * Day);
        var pastNoted = await s.AddAsync(AppointmentStatus.Rejected, Day, note: "Fully booked");
        var pastPlain = await s.AddAsync(AppointmentStatus.Completed, -Day);

        var lists = await s.Service.GetClientAppointmentsAsync(s.ClientId);

        Assert.AreEqual("Bring water", lists.Upcoming.Single(r => r.Id == upNoted).ProviderNote);
        Assert.IsNull(lists.Upcoming.Single(r => r.Id == upPlain).ProviderNote);
        Assert.AreEqual("Fully booked", lists.Past.Single(r => r.Id == pastNoted).ProviderNote);
        Assert.IsNull(lists.Past.Single(r => r.Id == pastPlain).ProviderNote);
    }

    // ---- Cancel button ----

    // The Cancel button shows only for Pending or Approved with at least 2 hours to go.
    [TestMethod]
    [DataRow(AppointmentStatus.Approved, 180, true)]
    [DataRow(AppointmentStatus.Approved, 121, true)]
    [DataRow(AppointmentStatus.Approved, 90, false)]
    [DataRow(AppointmentStatus.Approved, -10, false)]
    [DataRow(AppointmentStatus.Pending, 1440, true)]
    [DataRow(AppointmentStatus.Pending, 60, false)]
    public async Task GivenUpcomingAppointment_WhenListed_ThenCanCancelFollowsThe2HourRule(
        AppointmentStatus status, int minutesFromNow, bool expected)
    {
        using var s = await Setup.CreateAsync();
        await s.AddAsync(status, minutesFromNow);

        var row = (await s.Service.GetClientAppointmentsAsync(s.ClientId)).Upcoming.Single();

        Assert.AreEqual(expected, row.CanCancel);
    }

    // Nothing in Past can be cancelled.
    [TestMethod]
    public async Task GivenPastAppointments_WhenListed_ThenNoneCanBeCancelled()
    {
        using var s = await Setup.CreateAsync();
        await s.AddAsync(AppointmentStatus.Cancelled, Day);
        await s.AddAsync(AppointmentStatus.Rejected, Day);
        await s.AddAsync(AppointmentStatus.Approved, -2 * Day);
        await s.AddAsync(AppointmentStatus.Completed, -Day);

        var lists = await s.Service.GetClientAppointmentsAsync(s.ClientId);

        Assert.HasCount(4, lists.Past);
        Assert.IsTrue(lists.Past.All(r => !r.CanCancel));
    }
}