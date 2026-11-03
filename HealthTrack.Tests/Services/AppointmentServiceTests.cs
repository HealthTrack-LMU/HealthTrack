using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Tests.Web;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Services;

// REQ-FUNC-6.4, BR-04, Appendix C.1: a provider never has two overlapping Approved appointments.
// Two ranges overlap only if A.start < B.end and A.end > B.start, so back-to-back is allowed.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentServiceTests
{
    // Tomorrow, so every time below is a normal future time.
    private static readonly DateTime Day = DateTime.UtcNow.Date.AddDays(1);

    private static DateTime At(int hour, int minute = 0) => Day.AddHours(hour).AddMinutes(minute);

    // Gives each test its own database, a provider, a client and ONE existing appointment (10:00 to 11:00).
    private sealed class Arrangement : IDisposable
    {
        private readonly HealthTrackFactory _factory = new();
        private IServiceScope? _scope;

        public AppointmentService Service { get; private set; } = null!;
        public string ProviderId { get; private set; } = string.Empty;
        public int ExistingId { get; private set; }

        public static async Task<Arrangement> CreateAsync(AppointmentStatus existingStatus)
        {
            var a = new Arrangement();
            a.ProviderId = await a._factory.CreateUserAsync("provider@test.local", "Str0ng!Pass", AppRoles.Trainer);
            var clientId = await a._factory.CreateUserAsync("client@test.local", "Str0ng!Pass", AppRoles.Client);

            a._scope = a._factory.Services.CreateScope();
            var db = a._scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var existing = new Appointment
            {
                ClientId = clientId, ProviderId = a.ProviderId,
                StartUtc = At(10), EndUtc = At(11),
                Status = existingStatus, ReasonEnc = "Check-in"
            };
            db.Appointments.Add(existing);
            await db.SaveChangesAsync();

            a.ExistingId = existing.Id;
            a.Service = new AppointmentService(
            db, a._scope.ServiceProvider.GetRequiredService<IEncryptionService>(), new NotificationService(db));
            return a;
        }

        // A second provider, to show that other providers are not blocked.
        public Task<string> OtherProviderAsync() =>
            _factory.CreateUserAsync("other@test.local", "Str0ng!Pass", AppRoles.Trainer);

        public void Dispose()
        {
            _scope?.Dispose();
            _factory.Dispose();
        }
    }

    // ---- Overlap is refused ----

    // The Gherkin case: 10:30 to 11:00 overlaps the Approved 10:00 to 11:00.
    [TestMethod]
    public async Task GivenApprovedAppointment_WhenRangeOverlaps_ThenItIsAConflict()
    {
        using var a = await Arrangement.CreateAsync(AppointmentStatus.Approved);

        Assert.IsTrue(await a.Service.HasOverlapAsync(a.ProviderId, At(10, 30), At(11)));
    }

    // A range that completely covers the existing one also overlaps.
    [TestMethod]
    public async Task GivenApprovedAppointment_WhenRangeCoversIt_ThenItIsAConflict()
    {
        using var a = await Arrangement.CreateAsync(AppointmentStatus.Approved);

        Assert.IsTrue(await a.Service.HasOverlapAsync(a.ProviderId, At(9), At(12)));
    }

    // ---- Back-to-back is allowed ----

    // 11:00 to 11:30 starts exactly when the existing one ends. 09:30 to 10:00 ends exactly when it starts.
    [TestMethod]
    [DataRow(11, 0, 11, 30)]
    [DataRow(9, 30, 10, 0)]
    public async Task GivenApprovedAppointment_WhenBackToBack_ThenThereIsNoConflict(int sh, int sm, int eh, int em)
    {
        using var a = await Arrangement.CreateAsync(AppointmentStatus.Approved);

        Assert.IsFalse(await a.Service.HasOverlapAsync(a.ProviderId, At(sh, sm), At(eh, em)));
    }

    // ---- Only Approved appointments block ----

    [TestMethod]
    [DataRow(AppointmentStatus.Pending)]
    [DataRow(AppointmentStatus.Rejected)]
    [DataRow(AppointmentStatus.Cancelled)]
    [DataRow(AppointmentStatus.Completed)]
    public async Task GivenNonApprovedAppointment_WhenRangeOverlaps_ThenItIsIgnored(AppointmentStatus status)
    {
        using var a = await Arrangement.CreateAsync(status);

        Assert.IsFalse(await a.Service.HasOverlapAsync(a.ProviderId, At(10, 30), At(11)));
    }

    // ---- Invalid range is rejected before any query ----

    // Start equal to end, or start after end.
    [TestMethod]
    [DataRow(11, 0, 11, 0)]
    [DataRow(11, 0, 10, 0)]
    public async Task GivenStartNotBeforeEnd_WhenChecked_ThenItIsRejected(int sh, int sm, int eh, int em)
    {
        using var a = await Arrangement.CreateAsync(AppointmentStatus.Approved);

        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => a.Service.HasOverlapAsync(a.ProviderId, At(sh, sm), At(eh, em)));
    }

    // ---- Scope of the check ----

    // The same time with a different provider is not a conflict.
    [TestMethod]
    public async Task GivenAnotherProvider_WhenSameTime_ThenThereIsNoConflict()
    {
        using var a = await Arrangement.CreateAsync(AppointmentStatus.Approved);
        var other = await a.OtherProviderAsync();

        Assert.IsFalse(await a.Service.HasOverlapAsync(other, At(10, 30), At(11)));
    }

    // When updating an appointment it must not conflict with itself (excludeId).
    [TestMethod]
    public async Task GivenSameAppointmentIsExcluded_WhenChecked_ThenItDoesNotConflictWithItself()
    {
        using var a = await Arrangement.CreateAsync(AppointmentStatus.Approved);

        Assert.IsFalse(await a.Service.HasOverlapAsync(a.ProviderId, At(10), At(11), a.ExistingId));
    }
}