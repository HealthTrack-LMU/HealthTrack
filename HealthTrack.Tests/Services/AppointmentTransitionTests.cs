using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Tests.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Services;

// REQ-FUNC-6.3, BR-05 and BR-04, Gherkin:
//   Given Trainer T has an Approved appointment from 10:00 to 11:00
//   And a Pending request from 10:30 to 11:00 exists
//   When T approves the pending request
//   Then the system refuses with a conflict message
//   And the request stays Pending
// Allowed changes: Pending to Approved, Rejected or Cancelled. Approved to Completed or Cancelled.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentTransitionTests
{
    // Tomorrow at the given local time, converted to UTC (the database keeps UTC).
    private static DateTime Slot(int hour, int minute = 0) =>
        DateTime.SpecifyKind(DateTime.Today.AddDays(1).AddHours(hour).AddMinutes(minute), DateTimeKind.Local)
            .ToUniversalTime();

    private static readonly DateOnly Tomorrow = DateOnly.FromDateTime(DateTime.Today.AddDays(1));

    // ---- The status rules (no database needed) ----

    // Checks all 25 pairs. Only the 5 allowed changes may pass.
    [TestMethod]
    public void GivenEveryStatusPair_WhenChecked_ThenOnlyTheAllowedChangesPass()
    {
        var allowed = new HashSet<(AppointmentStatus, AppointmentStatus)>
        {
            (AppointmentStatus.Pending, AppointmentStatus.Approved),
            (AppointmentStatus.Pending, AppointmentStatus.Rejected),
            (AppointmentStatus.Pending, AppointmentStatus.Cancelled),
            (AppointmentStatus.Approved, AppointmentStatus.Completed),
            (AppointmentStatus.Approved, AppointmentStatus.Cancelled)
        };

        foreach (var from in Enum.GetValues<AppointmentStatus>())
            foreach (var to in Enum.GetValues<AppointmentStatus>())
                Assert.AreEqual(allowed.Contains((from, to)), AppointmentService.CanChange(from, to), $"{from} to {to}");
    }

    // ---- Approve ----

    // The Gherkin scenario.
    [TestMethod]
    public async Task GivenOverlappingApprovedAppointment_WhenApproved_ThenItIsRefusedAndStaysPending()
    {
        using var f = await AppointmentFixture.CreateAsync();
        await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Approved);
        var pending = await f.AddAsync(Slot(10, 30), Slot(11), AppointmentStatus.Pending);

        var result = await f.Service.ApproveAsync(pending, f.ProviderId);

        Assert.AreEqual(TransitionOutcome.Conflict, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Pending, (await f.ReloadAsync(pending)).Status);
        // The message names the slot that blocks it.
        Assert.IsTrue(result.Message!.Contains("10:00") && result.Message.Contains("11:00"));
    }

    // Back-to-back is allowed: 11:00 to 11:30 right after 10:00 to 11:00.
    [TestMethod]
    public async Task GivenBackToBackRequest_WhenApproved_ThenItBecomesApproved()
    {
        using var f = await AppointmentFixture.CreateAsync();
        await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Approved);
        var pending = await f.AddAsync(Slot(11), Slot(11, 30), AppointmentStatus.Pending);

        var result = await f.Service.ApproveAsync(pending, f.ProviderId);

        Assert.AreEqual(TransitionOutcome.Done, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Approved, (await f.ReloadAsync(pending)).Status);
    }

    // A Rejected request cannot be approved later.
    [TestMethod]
    public async Task GivenRejectedAppointment_WhenApproved_ThenItIsRefused()
    {
        using var f = await AppointmentFixture.CreateAsync();
        var id = await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Rejected);

        var result = await f.Service.ApproveAsync(id, f.ProviderId);

        Assert.AreEqual(TransitionOutcome.InvalidChange, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Rejected, (await f.ReloadAsync(id)).Status);
    }

    // Only the assigned provider can act. Another provider, or an id that does not exist, is forbidden.
    [TestMethod]
    public async Task GivenAnotherProvider_WhenApproving_ThenItIsForbiddenAndStaysPending()
    {
        using var f = await AppointmentFixture.CreateAsync();
        var id = await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Pending);
        var other = await f.OtherProviderAsync();

        var result = await f.Service.ApproveAsync(id, other);
        var missing = await f.Service.ApproveAsync(9999, f.ProviderId);

        Assert.AreEqual(TransitionOutcome.Forbidden, result.Outcome);
        Assert.AreEqual(TransitionOutcome.Forbidden, missing.Outcome);
        Assert.AreEqual(AppointmentStatus.Pending, (await f.ReloadAsync(id)).Status);
    }

    // ---- Reject ----

    [TestMethod]
    public async Task GivenPendingAppointment_WhenRejectedWithNote_ThenItIsRejectedAndTheNoteIsSaved()
    {
        using var f = await AppointmentFixture.CreateAsync();
        var id = await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Pending);

        var result = await f.Service.RejectAsync(id, f.ProviderId, "Not available that day");

        var saved = await f.ReloadAsync(id);
        Assert.AreEqual(TransitionOutcome.Done, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Rejected, saved.Status);
        Assert.AreEqual("Not available that day", saved.ProviderNote);
    }

    // Approved can only be completed or cancelled, never rejected.
    [TestMethod]
    public async Task GivenApprovedAppointment_WhenRejected_ThenItIsRefused()
    {
        using var f = await AppointmentFixture.CreateAsync();
        var id = await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Approved);

        var result = await f.Service.RejectAsync(id, f.ProviderId);

        Assert.AreEqual(TransitionOutcome.InvalidChange, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Approved, (await f.ReloadAsync(id)).Status);
    }

    // ---- Cancel and Complete ----

    [TestMethod]
    [DataRow(AppointmentStatus.Pending)]
    [DataRow(AppointmentStatus.Approved)]
    public async Task GivenPendingOrApprovedAppointment_WhenCancelled_ThenItIsCancelled(AppointmentStatus start)
    {
        using var f = await AppointmentFixture.CreateAsync();
        var id = await f.AddAsync(Slot(10), Slot(11), start);

        var result = await f.Service.CancelAsync(id, f.ProviderId, "Provider unwell");

        Assert.AreEqual(TransitionOutcome.Done, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Cancelled, (await f.ReloadAsync(id)).Status);
    }

    [TestMethod]
    public async Task GivenCompletedAppointment_WhenCancelled_ThenItIsRefused()
    {
        using var f = await AppointmentFixture.CreateAsync();
        var id = await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Completed);

        var result = await f.Service.CancelAsync(id, f.ProviderId);

        Assert.AreEqual(TransitionOutcome.InvalidChange, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Completed, (await f.ReloadAsync(id)).Status);
    }

    [TestMethod]
    public async Task GivenApprovedAppointment_WhenCompleted_ThenItIsCompleted()
    {
        using var f = await AppointmentFixture.CreateAsync();
        var id = await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Approved);

        var result = await f.Service.CompleteAsync(id, f.ProviderId);

        Assert.AreEqual(TransitionOutcome.Done, result.Outcome);
        Assert.AreEqual(AppointmentStatus.Completed, (await f.ReloadAsync(id)).Status);
    }

    // ---- Update (date, time, note) ----

    // The time moves, the length stays the same, and the note is saved.
    [TestMethod]
    public async Task GivenApprovedAppointment_WhenUpdatedToFreeTime_ThenTimeAndNoteAreChanged()
    {
        using var f = await AppointmentFixture.CreateAsync();
        var id = await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Approved);

        var result = await f.Service.UpdateAsync(id, f.ProviderId, Tomorrow, new TimeOnly(14, 0), "Moved to the afternoon");

        var saved = await f.ReloadAsync(id);
        Assert.AreEqual(TransitionOutcome.Done, result.Outcome);
        Assert.AreEqual(Slot(14), saved.StartUtc);
        Assert.AreEqual(Slot(15), saved.EndUtc);
        Assert.AreEqual("Moved to the afternoon", saved.ProviderNote);
        Assert.AreEqual(AppointmentStatus.Approved, saved.Status);
    }

    // Moving an Approved appointment onto another Approved one is refused and nothing changes.
    [TestMethod]
    public async Task GivenApprovedAppointment_WhenUpdatedOntoAnotherApprovedOne_ThenItIsRefused()
    {
        using var f = await AppointmentFixture.CreateAsync();
        await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Approved);
        var moving = await f.AddAsync(Slot(14), Slot(15), AppointmentStatus.Approved);

        var result = await f.Service.UpdateAsync(moving, f.ProviderId, Tomorrow, new TimeOnly(10, 30), null);

        Assert.AreEqual(TransitionOutcome.Conflict, result.Outcome);
        Assert.AreEqual(Slot(14), (await f.ReloadAsync(moving)).StartUtc);
    }

    // A Cancelled appointment cannot be updated.
    [TestMethod]
    public async Task GivenCancelledAppointment_WhenUpdated_ThenItIsRefused()
    {
        using var f = await AppointmentFixture.CreateAsync();
        var id = await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Cancelled);

        var result = await f.Service.UpdateAsync(id, f.ProviderId, Tomorrow, new TimeOnly(14, 0), null);

        Assert.AreEqual(TransitionOutcome.InvalidChange, result.Outcome);
    }

    
    // ---- Audit ----

    // Every change writes an audit entry for the provider who made it.
    [TestMethod]
    public async Task GivenProviderApproves_WhenSaved_ThenAnAuditEntryIsRecorded()
    {
        using var f = await AppointmentFixture.CreateAsync();
        var id = await f.AddAsync(Slot(10), Slot(11), AppointmentStatus.Pending);

        await f.Service.ApproveAsync(id, f.ProviderId);

        var detail = $"Appointment {id}";
        Assert.IsTrue(await f.Db.AuditLogs.AnyAsync(a =>
            a.UserId == f.ProviderId && a.Action == "AppointmentApproved" && a.Detail == detail));
    }
}

// Gives each test its own database, a provider and a client, and a way to add appointments.
internal sealed class AppointmentFixture : IDisposable
{
    private readonly HealthTrackFactory _factory = new();
    private IServiceScope? _scope;

    public ApplicationDbContext Db { get; private set; } = null!;
    public AppointmentService Service { get; private set; } = null!;
    public string ProviderId { get; private set; } = string.Empty;
    public string ClientId { get; private set; } = string.Empty;

    public static async Task<AppointmentFixture> CreateAsync()
    {
        var f = new AppointmentFixture();
        f.ProviderId = await f._factory.CreateUserAsync("provider@test.local", "Str0ng!Pass", AppRoles.Trainer);
        f.ClientId = await f._factory.CreateUserAsync("client@test.local", "Str0ng!Pass", AppRoles.Client);
        f._scope = f._factory.Services.CreateScope();
        f.Db = f._scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        f.Service = f._scope.ServiceProvider.GetRequiredService<AppointmentService>();
        return f;
    }

    // Adds an appointment for the provider straight to the database and returns its id.
    public async Task<int> AddAsync(DateTime startUtc, DateTime endUtc, AppointmentStatus status)
    {
        var appointment = new Appointment
        {
            ClientId = ClientId, ProviderId = ProviderId, StartUtc = startUtc, EndUtc = endUtc,
            Status = status, ReasonEnc = "Check-in"
        };
        Db.Appointments.Add(appointment);
        await Db.SaveChangesAsync();
        return appointment.Id;
    }

    // Reads the appointment again from the database, to see what was really saved.
    public Task<Appointment> ReloadAsync(int id) =>
        Db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id);

    // A second provider, to show that other providers cannot act.
    public Task<string> OtherProviderAsync() =>
        _factory.CreateUserAsync("other@test.local", "Str0ng!Pass", AppRoles.Trainer);

    public void Dispose()
    {
        _scope?.Dispose();
        _factory.Dispose();
    }
}