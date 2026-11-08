using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Tests.Web;
using HealthTrack.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Services;

// REQ-FUNC-6.6: a provider sees a Pending queue and an agenda of Approved appointments ordered by time.
// Also the provider dropdown: active Trainers only.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentProviderListTests
{
    // Gives each test its own database, two providers, a client and a service.
    private sealed class Arrangement : IDisposable
    {
        private readonly HealthTrackFactory _factory = new();
        private IServiceScope? _scope;

        public ApplicationDbContext Db { get; private set; } = null!;
        public AppointmentService Service { get; private set; } = null!;
        public string ProviderId { get; private set; } = string.Empty;
        public string OtherProviderId { get; private set; } = string.Empty;
        public string ClientId { get; private set; } = string.Empty;

        public static async Task<Arrangement> CreateAsync()
        {
            var a = new Arrangement();
            a.ProviderId = await a._factory.CreateUserAsync("pl-provider@test.local", "Str0ng!Pass", AppRoles.Trainer);
            a.OtherProviderId = await a._factory.CreateUserAsync("pl-other@test.local", "Str0ng!Pass", AppRoles.Trainer);
            a.ClientId = await a._factory.CreateUserAsync("pl-client@test.local", "Str0ng!Pass", AppRoles.Client);

            a._scope = a._factory.Services.CreateScope();
            a.Db = a._scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            a.Service = a._scope.ServiceProvider.GetRequiredService<AppointmentService>();
            return a;
        }

        public Task<string> CreateUserAsync(string email, string role, bool isActive = true) =>
            _factory.CreateUserAsync(email, "Str0ng!Pass", role, isActive);

        // Changes a user's name and specialty directly in the database.
        public async Task SetProfileAsync(string userId, string fullName, string? specialty)
        {
            var user = await Db.Users.SingleAsync(u => u.Id == userId);
            user.FullName = fullName;
            user.Specialty = specialty;
            await Db.SaveChangesAsync();
        }

        // Saves an appointment that starts the given minutes from now (negative means in the past).
        public async Task<int> AddAsync(AppointmentStatus status, int minutesFromNow, string? providerId = null,
            int durationMinutes = 45, string reason = "Check-in", string? note = null)
        {
            var encryption = _scope!.ServiceProvider.GetRequiredService<IEncryptionService>();
            var start = DateTime.UtcNow.AddMinutes(minutesFromNow);
            var appointment = new Appointment
            {
                ClientId = ClientId, ProviderId = providerId ?? ProviderId,
                StartUtc = start, EndUtc = start.AddMinutes(durationMinutes),
                Status = status, ReasonEnc = encryption.Encrypt(reason)!, ProviderNote = note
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

    private static int[] Ids(IEnumerable<AppointmentRow> rows) => rows.Select(r => r.Id).ToArray();

    // ---- Pending queue ----

    [TestMethod]
    public async Task GivenPendingAppointments_WhenProviderListed_ThenQueueHasOnlyUnendedOnesSoonestFirst()
    {
        using var a = await Arrangement.CreateAsync();
        var later = await a.AddAsync(AppointmentStatus.Pending, 3 * Day);
        var sooner = await a.AddAsync(AppointmentStatus.Pending, Day);
        await a.AddAsync(AppointmentStatus.Pending, -Day);   // ended, so not in the queue
        var middle = await a.AddAsync(AppointmentStatus.Pending, 2 * Day);

        var lists = await a.Service.GetProviderListsAsync(a.ProviderId);

        CollectionAssert.AreEqual(new[] { sooner, middle, later }, Ids(lists.Pending));
        Assert.IsEmpty(lists.Agenda);
    }

    // ---- Agenda ----

    [TestMethod]
    public async Task GivenApprovedAppointments_WhenProviderListed_ThenAgendaKeepsEndedOnesAndIsSoonestFirst()
    {
        // D3: an Approved appointment that has ended stays until the provider marks it Completed.
        using var a = await Arrangement.CreateAsync();
        var later = await a.AddAsync(AppointmentStatus.Approved, 3 * Day);
        var inProgress = await a.AddAsync(AppointmentStatus.Approved, -10);
        var ended = await a.AddAsync(AppointmentStatus.Approved, -2 * Day);
        var sooner = await a.AddAsync(AppointmentStatus.Approved, Day);
        await a.AddAsync(AppointmentStatus.Completed, -3 * Day);
        await a.AddAsync(AppointmentStatus.Rejected, -3 * Day);
        await a.AddAsync(AppointmentStatus.Cancelled, -3 * Day);

        var lists = await a.Service.GetProviderListsAsync(a.ProviderId);

        CollectionAssert.AreEqual(new[] { ended, inProgress, sooner, later }, Ids(lists.Agenda));
        Assert.IsEmpty(lists.Pending);
    }

    // CanComplete: only an Approved appointment that has started.
    [TestMethod]
    public async Task GivenAppointments_WhenProviderListed_ThenCanCompleteIsTrueOnlyForStartedApproved()
    {
        using var a = await Arrangement.CreateAsync();
        var started = await a.AddAsync(AppointmentStatus.Approved, -10);
        var ended = await a.AddAsync(AppointmentStatus.Approved, -2 * Day);
        var future = await a.AddAsync(AppointmentStatus.Approved, Day);
        var pending = await a.AddAsync(AppointmentStatus.Pending, Day);

        var lists = await a.Service.GetProviderListsAsync(a.ProviderId);

        Assert.IsTrue(lists.Agenda.Single(r => r.Id == started).CanComplete);
        Assert.IsTrue(lists.Agenda.Single(r => r.Id == ended).CanComplete);
        Assert.IsFalse(lists.Agenda.Single(r => r.Id == future).CanComplete);
        Assert.IsFalse(lists.Pending.Single(r => r.Id == pending).CanComplete);
    }

    // ---- Other statuses and other providers ----

    [TestMethod]
    public async Task GivenRejectedCancelledAndCompleted_WhenProviderListed_ThenNeitherListShowsThem()
    {
        using var a = await Arrangement.CreateAsync();
        await a.AddAsync(AppointmentStatus.Rejected, Day);
        await a.AddAsync(AppointmentStatus.Cancelled, Day);
        await a.AddAsync(AppointmentStatus.Completed, Day);

        var lists = await a.Service.GetProviderListsAsync(a.ProviderId);

        Assert.IsEmpty(lists.Pending);
        Assert.IsEmpty(lists.Agenda);
    }

    [TestMethod]
    public async Task GivenAnotherProvidersAppointments_WhenProviderListed_ThenNeitherListShowsThem()
    {
        using var a = await Arrangement.CreateAsync();
        var mine = await a.AddAsync(AppointmentStatus.Pending, Day);
        await a.AddAsync(AppointmentStatus.Pending, Day, a.OtherProviderId);
        await a.AddAsync(AppointmentStatus.Approved, Day, a.OtherProviderId);

        var lists = await a.Service.GetProviderListsAsync(a.ProviderId);

        CollectionAssert.AreEqual(new[] { mine }, Ids(lists.Pending));
        Assert.IsEmpty(lists.Agenda);
    }

    // ---- What a row shows ----

    [TestMethod]
    public async Task GivenEncryptedReason_WhenProviderListed_ThenReasonIsReturnedDecrypted()
    {
        using var a = await Arrangement.CreateAsync();
        var id = await a.AddAsync(AppointmentStatus.Pending, Day, reason: "Knee pain after running");
        var stored = await a.Db.Appointments.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.AreNotEqual("Knee pain after running", stored.ReasonEnc);

        var row = (await a.Service.GetProviderListsAsync(a.ProviderId)).Pending.Single();

        Assert.AreEqual("Knee pain after running", row.Reason);
    }

    [TestMethod]
    public async Task GivenAppointment_WhenProviderListed_ThenRowShowsClientLocalTimeLengthStatusAndNote()
    {
        using var a = await Arrangement.CreateAsync();
        await a.SetProfileAsync(a.ClientId, "Casey Client", null);
        var id = await a.AddAsync(AppointmentStatus.Approved, Day, durationMinutes: 30, note: "Bring your results");
        var saved = await a.Db.Appointments.AsNoTracking().SingleAsync(x => x.Id == id);

        var row = (await a.Service.GetProviderListsAsync(a.ProviderId)).Agenda.Single();

        Assert.AreEqual(id, row.Id);
        Assert.AreEqual("Casey Client", row.ClientName);
        Assert.AreEqual(DateTime.SpecifyKind(saved.StartUtc, DateTimeKind.Utc).ToLocalTime(), row.StartLocal);
        Assert.AreEqual(30, row.DurationMinutes);
        Assert.AreEqual(AppointmentStatus.Approved, row.Status);
        Assert.AreEqual("Bring your results", row.ProviderNote);
    }

    // ---- Provider dropdown ----

    [TestMethod]
    public async Task GivenUsersOfEveryKind_WhenProvidersListed_ThenOnlyActiveTrainersAreReturnedByName()
    {
        using var a = await Arrangement.CreateAsync();
        var zed = await a.CreateUserAsync("pl-zed@test.local", AppRoles.Trainer);
        var abe = await a.CreateUserAsync("pl-abe@test.local", AppRoles.Trainer);
        var inactive = await a.CreateUserAsync("pl-off@test.local", AppRoles.Trainer, isActive: false);
        var admin = await a.CreateUserAsync("pl-admin@test.local", AppRoles.Administrator);
        await a.SetProfileAsync(zed, "Zed Trainer", null);
        await a.SetProfileAsync(abe, "Abe Trainer", null);
        await a.SetProfileAsync(inactive, "Aaa Inactive", null);
        await a.SetProfileAsync(a.ClientId, "Aaa Client", null);
        await a.SetProfileAsync(admin, "Aaa Admin", null);

        var options = await a.Service.GetProvidersAsync();

        var ids = options.Select(o => o.Id).ToList();
        CollectionAssert.DoesNotContain(ids, inactive);
        CollectionAssert.DoesNotContain(ids, a.ClientId);
        CollectionAssert.DoesNotContain(ids, admin);
        CollectionAssert.Contains(ids, abe);
        CollectionAssert.Contains(ids, zed);
        Assert.IsLessThan(ids.IndexOf(zed), ids.IndexOf(abe), "ordered by FullName");
    }

    [TestMethod]
    public async Task GivenSpecialty_WhenProvidersListed_ThenDisplayNameIncludesItOnlyWhenNotBlank()
    {
        using var a = await Arrangement.CreateAsync();
        await a.SetProfileAsync(a.ProviderId, "Pat Physio", "Physiotherapy");
        await a.SetProfileAsync(a.OtherProviderId, "Sam Coach", "   ");

        var options = await a.Service.GetProvidersAsync();

        Assert.AreEqual("Pat Physio, Physiotherapy", options.Single(o => o.Id == a.ProviderId).DisplayName);
        Assert.AreEqual("Sam Coach", options.Single(o => o.Id == a.OtherProviderId).DisplayName);
    }
}
