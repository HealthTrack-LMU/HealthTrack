using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Tests.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Services;

// REQ-FUNC-6.5, Gherkin:
//   Given an Approved appointment starts in 90 minutes
//   When the Client tries to cancel it
//   Then cancellation is refused
// A Client may cancel only their own Pending or Approved appointment, at least 2 hours before it starts.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentClientCancelTests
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
            s.ProviderId = await s._factory.CreateUserAsync("cc-provider@test.local", "Str0ng!Pass", AppRoles.Trainer);
            s.ClientId = await s._factory.CreateUserAsync("cc-client@test.local", "Str0ng!Pass", AppRoles.Client);
            s.OtherClientId = await s._factory.CreateUserAsync("cc-other@test.local", "Str0ng!Pass", AppRoles.Client);

            s._scope = s._factory.Services.CreateScope();
            s.Db = s._scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            s.Service = s._scope.ServiceProvider.GetRequiredService<AppointmentService>();
            return s;
        }

        // Saves a 45 minute appointment for ClientId that starts the given minutes from now.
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

        public async Task<Appointment> ReloadAsync(int id) =>
            await Db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id);

        public void Dispose()
        {
            _scope?.Dispose();
            _factory.Dispose();
        }
    }

    // ---- The 2 hour rule ----

    // The Gherkin case: 90 minutes before the start, so it is refused and stays Approved.
    [TestMethod]
    public async Task GivenApprovedStartsIn90Minutes_WhenClientCancels_ThenItIsRefused()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Approved, 90);

        var result = await s.Service.CancelAsClientAsync(id, s.ClientId);

        Assert.AreEqual(TransitionOutcome.InvalidChange, result.Outcome);
        StringAssert.Contains(result.Message!, "2 hours");
        Assert.AreEqual(AppointmentStatus.Approved, (await s.ReloadAsync(id)).Status);
    }

    // Just under 2 hours is refused, and an appointment that already started is refused too.
    [TestMethod]
    [DataRow(119)]
    [DataRow(30)]
    [DataRow(-10)]
    public async Task GivenLessThan2HoursLeft_WhenClientCancels_ThenItIsRefused(int minutesFromNow)
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Approved, minutesFromNow);

        var result = await s.Service.CancelAsClientAsync(id, s.ClientId);

        Assert.AreEqual(TransitionOutcome.InvalidChange, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Approved, (await s.ReloadAsync(id)).Status);
    }

    // 2 hours or more before the start, a Pending or Approved appointment can be cancelled.
    [TestMethod]
    [DataRow(AppointmentStatus.Approved, 121)]
    [DataRow(AppointmentStatus.Approved, 1440)]
    [DataRow(AppointmentStatus.Pending, 121)]
    [DataRow(AppointmentStatus.Pending, 1440)]
    public async Task GivenAtLeast2HoursLeft_WhenClientCancels_ThenItIsCancelled(AppointmentStatus status, int minutesFromNow)
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(status, minutesFromNow);

        var result = await s.Service.CancelAsClientAsync(id, s.ClientId);

        Assert.AreEqual(TransitionOutcome.Done, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Cancelled, (await s.ReloadAsync(id)).Status);
    }

    // ---- Only the owner can cancel ----

    // Another client, the provider, or an id that does not exist all get Forbidden and nothing changes.
    [TestMethod]
    public async Task GivenSomeoneElse_WhenTheyTryToCancel_ThenItIsForbiddenAndNothingChanges()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Approved, 1440);

        var otherClient = await s.Service.CancelAsClientAsync(id, s.OtherClientId);
        var provider = await s.Service.CancelAsClientAsync(id, s.ProviderId);
        var missing = await s.Service.CancelAsClientAsync(id + 999, s.ClientId);

        Assert.AreEqual(TransitionOutcome.Forbidden, otherClient.Outcome);
        Assert.AreEqual(TransitionOutcome.Forbidden, provider.Outcome);
        Assert.AreEqual(TransitionOutcome.Forbidden, missing.Outcome);
        Assert.AreEqual(AppointmentStatus.Approved, (await s.ReloadAsync(id)).Status);
    }

    // ---- Only Pending and Approved can be cancelled (BR-05) ----

    [TestMethod]
    [DataRow(AppointmentStatus.Rejected)]
    [DataRow(AppointmentStatus.Cancelled)]
    [DataRow(AppointmentStatus.Completed)]
    public async Task GivenFinishedStatus_WhenClientCancels_ThenItIsRefused(AppointmentStatus status)
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(status, 1440);

        var result = await s.Service.CancelAsClientAsync(id, s.ClientId);

        Assert.AreEqual(TransitionOutcome.InvalidChange, result.Outcome);
        Assert.AreEqual(status, (await s.ReloadAsync(id)).Status);
    }

    // ---- Audit ----

    [TestMethod]
    public async Task GivenClientCancels_WhenSaved_ThenAnAuditEntryIsRecorded()
    {
        using var s = await Setup.CreateAsync();
        var id = await s.AddAsync(AppointmentStatus.Approved, 1440);

        await s.Service.CancelAsClientAsync(id, s.ClientId);

        var detail = $"Appointment {id}";
        Assert.IsTrue(await s.Db.AuditLogs.AnyAsync(a =>
            a.UserId == s.ClientId && a.Action == "AppointmentCancelled" && a.Detail == detail));
    }
}