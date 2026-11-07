using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Tests.Web;
using HealthTrack.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Services;

// REQ-FUNC-6.1, 6.4, BR-04, Appendix C.1: the service itself refuses bad requests (past, wrong length,
// missing date or time) and requests that overlap an Approved appointment of the same provider.
// Gherkin: Approved 10:00-11:00, request 10:30-11:00 is refused. Back-to-back is allowed.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentRequestRulesTests
{
    private static readonly DateOnly Tomorrow = DateOnly.FromDateTime(DateTime.Today.AddDays(1));

    // Tomorrow at the given local time, converted to UTC the same way the service does it.
    private static DateTime Slot(int hour, int minute = 0) =>
        DateTime.SpecifyKind(Tomorrow.ToDateTime(new TimeOnly(hour, minute)), DateTimeKind.Local).ToUniversalTime();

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
        public string OtherClientId { get; private set; } = string.Empty;

        public static async Task<Arrangement> CreateAsync()
        {
            var a = new Arrangement();
            a.ProviderId = await a._factory.CreateUserAsync("rr-provider@test.local", "Str0ng!Pass", AppRoles.Trainer);
            a.OtherProviderId = await a._factory.CreateUserAsync("rr-other@test.local", "Str0ng!Pass", AppRoles.Trainer);
            a.ClientId = await a._factory.CreateUserAsync("rr-client@test.local", "Str0ng!Pass", AppRoles.Client);
            a.OtherClientId = await a._factory.CreateUserAsync("rr-client2@test.local", "Str0ng!Pass", AppRoles.Client);

            a._scope = a._factory.Services.CreateScope();
            a.Db = a._scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            a.Service = a._scope.ServiceProvider.GetRequiredService<AppointmentService>();
            return a;
        }

        // An appointment of another client, straight in the database.
        public async Task AddAsync(DateTime startUtc, DateTime endUtc, AppointmentStatus status, string? providerId = null)
        {
            Db.Appointments.Add(new Appointment
            {
                ClientId = OtherClientId, ProviderId = providerId ?? ProviderId,
                StartUtc = startUtc, EndUtc = endUtc, Status = status, ReasonEnc = "Check-in"
            });
            await Db.SaveChangesAsync();
        }

        public AppointmentRequestViewModel Request(DateOnly? date, TimeOnly? time, int minutes = 45) => new()
        {
            ProviderId = ProviderId, Date = date, Time = time, DurationMinutes = minutes, Reason = "Check-in"
        };

        public Task<int> CountAsync() => Db.Appointments.CountAsync(x => x.ClientId == ClientId);

        public Task<bool> ProviderNotifiedAsync() => Db.Notifications.AnyAsync(n => n.UserId == ProviderId);

        public void Dispose()
        {
            _scope?.Dispose();
            _factory.Dispose();
        }
    }

    // ---- Bad input ----

    [TestMethod]
    public async Task GivenStartInThePast_WhenRequested_ThenItIsRefusedAndNothingIsSaved()
    {
        using var a = await Arrangement.CreateAsync();
        var past = DateTime.Now.AddHours(-3);

        var result = await a.Service.RequestAsync(a.ClientId,
            a.Request(DateOnly.FromDateTime(past), TimeOnly.FromDateTime(past)));

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error));
        Assert.AreEqual(0, await a.CountAsync());
        Assert.IsFalse(await a.ProviderNotifiedAsync());
    }

    [TestMethod]
    [DataRow(20)]
    [DataRow(90)]
    public async Task GivenWrongDuration_WhenRequested_ThenItIsRefusedAndNothingIsSaved(int minutes)
    {
        using var a = await Arrangement.CreateAsync();

        var result = await a.Service.RequestAsync(a.ClientId, a.Request(Tomorrow, new TimeOnly(10, 0), minutes));

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error));
        Assert.AreEqual(0, await a.CountAsync());
    }

    [TestMethod]
    public async Task GivenMissingDateOrTime_WhenRequested_ThenItIsRefusedWithoutAnException()
    {
        using var a = await Arrangement.CreateAsync();

        var noDate = await a.Service.RequestAsync(a.ClientId, a.Request(null, new TimeOnly(10, 0)));
        var noTime = await a.Service.RequestAsync(a.ClientId, a.Request(Tomorrow, null));

        Assert.IsFalse(noDate.Succeeded);
        Assert.IsFalse(noTime.Succeeded);
        Assert.AreEqual(0, await a.CountAsync());
    }

    // ---- Reason (required, at most 500 characters) ----

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("a")]   // replaced below by 501 characters
    public async Task GivenBadReason_WhenRequested_ThenItIsRefusedAndNothingIsSavedOrNotified(string reason)
    {
        using var a = await Arrangement.CreateAsync();
        if (reason == "a") reason = new string('x', 501);
        var request = a.Request(Tomorrow, new TimeOnly(10, 0));
        request.Reason = reason;

        var result = await a.Service.RequestAsync(a.ClientId, request);

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error));
        Assert.AreEqual(0, await a.CountAsync());
        Assert.IsFalse(await a.ProviderNotifiedAsync());
    }

    [TestMethod]
    public async Task GivenReasonOf500Characters_WhenRequested_ThenItIsSaved()
    {
        using var a = await Arrangement.CreateAsync();
        var request = a.Request(Tomorrow, new TimeOnly(10, 0));
        request.Reason = new string('x', 500);

        var result = await a.Service.RequestAsync(a.ClientId, request);

        Assert.IsTrue(result.Succeeded, result.Error);
    }

    // ---- Overlap with an Approved appointment (D1) ----

    [TestMethod]
    public async Task GivenOverlapWithApproved_WhenRequested_ThenItIsRefusedWithoutRevealingTheOtherClient()
    {
        using var a = await Arrangement.CreateAsync();
        await a.AddAsync(Slot(10), Slot(11), AppointmentStatus.Approved);

        var result = await a.Service.RequestAsync(a.ClientId, a.Request(Tomorrow, new TimeOnly(10, 30), 30));

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Error));
        Assert.DoesNotContain("10:00", result.Error!);
        Assert.DoesNotContain("11:00", result.Error!);
        Assert.AreEqual(0, await a.CountAsync());
        Assert.IsFalse(await a.ProviderNotifiedAsync());
    }

    // 11:00-11:30 right after, and 09:30-10:00 right before, an Approved 10:00-11:00.
    [TestMethod]
    [DataRow(11, 0)]
    [DataRow(9, 30)]
    public async Task GivenBackToBackWithApproved_WhenRequested_ThenItIsSavedAsPending(int hour, int minute)
    {
        using var a = await Arrangement.CreateAsync();
        await a.AddAsync(Slot(10), Slot(11), AppointmentStatus.Approved);

        var result = await a.Service.RequestAsync(a.ClientId, a.Request(Tomorrow, new TimeOnly(hour, minute), 30));

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(AppointmentStatus.Pending, result.Appointment!.Status);
        Assert.AreEqual(Slot(hour, minute), result.Appointment.StartUtc);
    }

    // Only Approved appointments block (Appendix C.1).
    [TestMethod]
    [DataRow(AppointmentStatus.Pending)]
    [DataRow(AppointmentStatus.Rejected)]
    [DataRow(AppointmentStatus.Cancelled)]
    [DataRow(AppointmentStatus.Completed)]
    public async Task GivenOverlapWithNonApproved_WhenRequested_ThenItIsSavedAsPending(AppointmentStatus other)
    {
        using var a = await Arrangement.CreateAsync();
        await a.AddAsync(Slot(10), Slot(11), other);

        var result = await a.Service.RequestAsync(a.ClientId, a.Request(Tomorrow, new TimeOnly(10, 30), 30));

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(AppointmentStatus.Pending, result.Appointment!.Status);
    }

    [TestMethod]
    public async Task GivenApprovedAtSameTimeForAnotherProvider_WhenRequested_ThenItIsSavedAsPending()
    {
        using var a = await Arrangement.CreateAsync();
        await a.AddAsync(Slot(10), Slot(11), AppointmentStatus.Approved, a.OtherProviderId);

        var result = await a.Service.RequestAsync(a.ClientId, a.Request(Tomorrow, new TimeOnly(10, 30), 30));

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(AppointmentStatus.Pending, result.Appointment!.Status);
    }
}
