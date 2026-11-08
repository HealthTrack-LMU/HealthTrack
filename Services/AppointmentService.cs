using System.Data;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

// Result of a request: the saved appointment, or an error message to show on the form.
public sealed record RequestResult(Appointment? Appointment, string? Error)
{
    public bool Succeeded => Appointment is not null;
}

// The Trainer dashboard's pending queue: how many requests await a decision, and the soonest few.
public sealed record PendingRequestList(int Total, IReadOnlyList<PendingRequest> Items);

// What happened when someone acted on an appointment.
public enum TransitionOutcome
{
    Done,           // the change was saved
    Forbidden,      // not this user's appointment (or it does not exist)
    InvalidChange,  // the status rules do not allow it (or it could not be saved)
    Conflict        // it would overlap another Approved appointment
}

public sealed record TransitionResult(TransitionOutcome Outcome, string? Message = null)
{
    public bool Succeeded => Outcome == TransitionOutcome.Done;
}

// Appointment rules: requesting, the overlap test and the status changes (BR-04, BR-05).
public class AppointmentService(
    ApplicationDbContext context,
    IEncryptionService encryption,
    NotificationService notifications,
    IAuditService audit)
{
    // A Client must cancel at least this long before the start (REQ-FUNC-6.5).
    public static readonly TimeSpan MinimumCancelNotice = TimeSpan.FromHours(2);

    // A Client requests an appointment (REQ-FUNC-6.1, 6.2, 6.4). It is saved as Pending and the provider is notified.
    // The service checks the rules itself, so a direct call cannot save a past, odd-length or overlapping request.
    public async Task<RequestResult> RequestAsync(string clientId, AppointmentRequestViewModel request)
    {
        if (request.Date is null || request.Time is null)
            return new RequestResult(null, "Please choose a date and time.");
        if (request.DurationMinutes is not (30 or 45 or 60))
            return new RequestResult(null, "Duration must be 30, 45 or 60 minutes.");

        // The reason is required and at most 500 characters (it is stored encrypted).
        var reason = (request.Reason ?? string.Empty).Trim();
        if (reason.Length == 0)
            return new RequestResult(null, "Please tell the provider what you would like to discuss.");
        if (reason.Length > 500)
            return new RequestResult(null, "The reason can be at most 500 characters.");

        // The form time is local time, the database keeps UTC.
        var localStart = DateTime.SpecifyKind(request.Date.Value.ToDateTime(request.Time.Value), DateTimeKind.Local);
        if (localStart <= DateTime.Now)
            return new RequestResult(null, "Choose a date and time in the future.");
        var startUtc = localStart.ToUniversalTime();
        var endUtc = startUtc.AddMinutes(request.DurationMinutes);

        try
        {
            // Serializable from before the overlap check, so two requests cannot both pass it (BR-04).
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable);

            // The provider must be an active Trainer, so a made-up id in the form is refused.
            if (!await IsActiveTrainerAsync(request.ProviderId))
                return new RequestResult(null, "Please choose a valid provider.");

            // Refused without naming the other appointment: it belongs to someone else.
            if (await FindConflictAsync(request.ProviderId, startUtc, endUtc) is not null)
                return new RequestResult(null, "The provider is not available at that time. Please choose another time.");

            var appointment = new Appointment
            {
                ClientId = clientId,
                ProviderId = request.ProviderId,
                StartUtc = startUtc,
                EndUtc = endUtc,
                ReasonEnc = encryption.Encrypt(reason)!,   // the reason is stored encrypted
                Status = AppointmentStatus.Pending
            };

            // The request and the provider alert are saved together: if the alert fails, nothing is kept.
            context.Appointments.Add(appointment);
            await context.SaveChangesAsync();

            var clientName = await NameOfAsync(clientId, "A client");
            if (await notifications.AddAsync(request.ProviderId, NotificationType.Alert,
                    $"{clientName} requested an appointment on {localStart:dd MMM yyyy} at {localStart:HH:mm}.",
                    relatedType: "Appointment", relatedId: appointment.Id) == AddResult.Failed)
            {
                context.ChangeTracker.Clear();
                return new RequestResult(null, "Your request could not be saved. Please try again.");
            }

            await transaction.CommitAsync();
            return new RequestResult(appointment, null);
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            context.ChangeTracker.Clear();   // the failed attempt's entities must not be reused
            return new RequestResult(null, "Your request could not be saved. Please try again.");
        }
    }

    // The allowed status changes (BR-05). Every other change is refused.
    //   Pending  to Approved, Rejected or Cancelled
    //   Approved to Completed or Cancelled
    public static bool CanChange(AppointmentStatus from, AppointmentStatus to) => (from, to) switch
    {
        (AppointmentStatus.Pending, AppointmentStatus.Approved) => true,
        (AppointmentStatus.Pending, AppointmentStatus.Rejected) => true,
        (AppointmentStatus.Pending, AppointmentStatus.Cancelled) => true,
        (AppointmentStatus.Approved, AppointmentStatus.Completed) => true,
        (AppointmentStatus.Approved, AppointmentStatus.Cancelled) => true,
        _ => false
    };

    // Approve a Pending request, unless it overlaps another Approved appointment of the same provider (BR-04).
    // Serializable, started before the overlap check, so two simultaneous approvals cannot both pass it.
    public Task<TransitionResult> ApproveAsync(int appointmentId, string providerId) =>
        RunSerializableAsync(async () =>
        {
            var appointment = await FindOwnedAsync(appointmentId, providerId);
            if (appointment is null) return Forbidden();
            if (!CanChange(appointment.Status, AppointmentStatus.Approved))
                return NotAllowed(appointment.Status, AppointmentStatus.Approved);

            // The message names the time slot that blocks it.
            var conflict = await FindConflictAsync(appointment.ProviderId, appointment.StartUtc, appointment.EndUtc, appointment.Id);
            if (conflict is not null)
                return new TransitionResult(TransitionOutcome.Conflict, ConflictMessage(conflict));

            var message = await ClientMessageAsync(appointment, StatusWord(AppointmentStatus.Approved));
            appointment.Status = AppointmentStatus.Approved;
            return await CommitAsync(providerId, "AppointmentApproved", appointment.Id, appointment.ClientId, message);
        });

    public Task<TransitionResult> RejectAsync(int appointmentId, string providerId, string? note = null) =>
        ChangeStatusAsync(appointmentId, providerId, AppointmentStatus.Rejected, "AppointmentRejected", note);

    public Task<TransitionResult> CancelAsync(int appointmentId, string providerId, string? note = null) =>
        ChangeStatusAsync(appointmentId, providerId, AppointmentStatus.Cancelled, "AppointmentCancelled", note);

    public Task<TransitionResult> CompleteAsync(int appointmentId, string providerId) =>
        ChangeStatusAsync(appointmentId, providerId, AppointmentStatus.Completed, "AppointmentCompleted", null);

    // A Client cancels their own Pending or Approved appointment, at least 2 hours before it starts.
    public async Task<TransitionResult> CancelAsClientAsync(int appointmentId, string clientId)
    {
        // Only the owner. A missing one and someone else's look the same.
        var appointment = await context.Appointments
            .FirstOrDefaultAsync(a => a.Id == appointmentId && a.ClientId == clientId);
        if (appointment is null) return Forbidden();
        if (!CanChange(appointment.Status, AppointmentStatus.Cancelled))
            return NotAllowed(appointment.Status, AppointmentStatus.Cancelled);

        // Less than 2 hours left (or already started) is refused.
        if (appointment.StartUtc - DateTime.UtcNow < MinimumCancelNotice)
            return new TransitionResult(TransitionOutcome.InvalidChange,
                "An appointment can only be cancelled at least 2 hours before it starts.");

        // The Client acted, so the provider is the one told.
        var clientName = await NameOfAsync(clientId, "A client");
        var local = ToLocal(appointment.StartUtc);
        var message = $"{clientName} cancelled their appointment on {local:dd MMM yyyy} at {local:HH:mm}.";

        appointment.Status = AppointmentStatus.Cancelled;
        return await CommitAsync(clientId, "AppointmentCancelled", appointment.Id, appointment.ProviderId, message, clearReminders: true);
    }

    // The Trainer dashboard's Pending requests (REQ-FUNC-3.6): this provider's Pending appointments that have not ended.
    // The COUNT covers all of them (it matches the Appointments page queue); the list is the soonest few. The encrypted
    // reason is never read here, and the requesting Client need not be assigned (same as the Appointments page).
    public async Task<PendingRequestList> GetPendingRequestsAsync(string providerId, DateTime nowUtc, int count = 5)
    {
        var pending = context.Appointments.AsNoTracking()
            .Where(a => a.ProviderId == providerId && a.Status == AppointmentStatus.Pending && a.EndUtc > nowUtc);

        var total = await pending.CountAsync();
        var rows = await pending
            .OrderBy(a => a.StartUtc).ThenBy(a => a.Id)
            .Take(Math.Clamp(count, 1, 50))
            .Select(a => new { a.Id, ClientName = a.Client.FullName, a.StartUtc, a.EndUtc })
            .ToListAsync();

        return new PendingRequestList(total,
            rows.Select(r => new PendingRequest(r.Id, r.ClientName, r.StartUtc, (int)(r.EndUtc - r.StartUtc).TotalMinutes)).ToList());
    }

    // The Client's next appointments for the dashboard (REQ-FUNC-2.4): Pending or Approved and not ended, soonest first.
    // Take runs in SQL and only provider name, times and status are read; the encrypted reason is never touched.
    public async Task<IReadOnlyList<UpcomingAppointment>> GetNextAppointmentsAsync(string clientId, DateTime nowUtc, int count = 5)
    {
        var rows = await context.Appointments.AsNoTracking()
            .Where(a => a.ClientId == clientId
                && (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Approved)
                && a.EndUtc > nowUtc)
            .OrderBy(a => a.StartUtc).ThenBy(a => a.Id)
            .Take(Math.Clamp(count, 1, 50))
            .Select(a => new { ProviderName = a.Provider.FullName, a.StartUtc, a.EndUtc, a.Status })
            .ToListAsync();

        return rows.Select(a => new UpcomingAppointment(a.StartUtc, a.EndUtc, a.ProviderName, a.Status)).ToList();
    }

    // The Client's own appointments, split into Upcoming and Past (REQ-FUNC-6.6).
    // Upcoming = Pending or Approved and not finished yet, soonest first. Past = the rest, newest first.
    public async Task<ClientAppointmentLists> GetClientAppointmentsAsync(string clientId)
    {
        var now = DateTime.UtcNow;

        var saved = await context.Appointments.AsNoTracking()
            .Where(a => a.ClientId == clientId)
            .Select(a => new { a.Id, ProviderName = a.Provider.FullName, a.StartUtc, a.EndUtc, a.Status, a.ProviderNote })
            .ToListAsync();

        // Build each row once, keeping the UTC times so the lists can be sorted.
        var all = saved.Select(a => new
        {
            a.StartUtc,
            a.EndUtc,
            a.Status,
            Row = new ClientAppointmentRow(
                a.Id,
                a.ProviderName,
                DateTime.SpecifyKind(a.StartUtc, DateTimeKind.Utc).ToLocalTime(),
                (int)(a.EndUtc - a.StartUtc).TotalMinutes,
                a.Status,
                CanCancelNow(a.Status, a.StartUtc, now), a.ProviderNote)
        }).ToList();

        var upcoming = all.Where(a => IsUpcoming(a.Status, a.EndUtc, now))
            .OrderBy(a => a.StartUtc).Select(a => a.Row).ToList();
        var past = all.Where(a => !IsUpcoming(a.Status, a.EndUtc, now))
            .OrderByDescending(a => a.StartUtc).Select(a => a.Row).ToList();

        return new ClientAppointmentLists(upcoming, past);
    }

    // The provider's Pending requests that have not ended, and the agenda of Approved appointments.
    // D3: an Approved appointment stays on the agenda after it ends, until the provider marks it Completed.
    public async Task<ProviderAppointmentLists> GetProviderListsAsync(string providerId)
    {
        var now = DateTime.UtcNow;

        var pending = await ProviderRowsAsync(providerId, AppointmentStatus.Pending, now);
        var agenda = await ProviderRowsAsync(providerId, AppointmentStatus.Approved, now);
        return new ProviderAppointmentLists(pending, agenda);
    }

    // One provider list: filtered and ordered in the database, then decrypted and converted to local time.
    private async Task<List<AppointmentRow>> ProviderRowsAsync(string providerId, AppointmentStatus status, DateTime now)
    {
        var rows = await context.Appointments.AsNoTracking()
            .Where(a => a.ProviderId == providerId && a.Status == status
                        && (status == AppointmentStatus.Approved || a.EndUtc > now))
            .OrderBy(a => a.StartUtc)
            .Select(a => new { a.Id, a.Client.FullName, a.StartUtc, a.EndUtc, a.ReasonEnc, a.Status, a.ProviderNote })
            .ToListAsync();

        return rows.Select(a => new AppointmentRow(
            a.Id, a.FullName, DateTime.SpecifyKind(a.StartUtc, DateTimeKind.Utc).ToLocalTime(),
            (int)(a.EndUtc - a.StartUtc).TotalMinutes, encryption.Decrypt(a.ReasonEnc)!, a.Status, a.ProviderNote,
            a.Status == AppointmentStatus.Approved && a.StartUtc <= now)).ToList();
    }

    // Active Trainers for the provider dropdown (a healthcare professional is a Trainer with a specialty).
    public async Task<IReadOnlyList<ProviderOption>> GetProvidersAsync()
    {
        var trainers = await (
            from ur in context.UserRoles
            join r in context.Roles on ur.RoleId equals r.Id
            join u in context.Users on ur.UserId equals u.Id
            where r.Name == AppRoles.Trainer && u.IsActive
            orderby u.FullName
            select new { u.Id, u.FullName, u.Specialty }).AsNoTracking().ToListAsync();

        return trainers.Select(t => new ProviderOption(
            t.Id, string.IsNullOrWhiteSpace(t.Specialty) ? t.FullName : $"{t.FullName}, {t.Specialty}")).ToList();
    }

    // Change the date, time and note. The length stays the same. Only Pending or Approved can be updated.
    public async Task<TransitionResult> UpdateAsync(
        int appointmentId, string providerId, DateOnly date, TimeOnly time, string? note)
    {
        var appointment = await FindOwnedAsync(appointmentId, providerId);
        if (appointment is null) return Forbidden();
        if (appointment.Status is not (AppointmentStatus.Pending or AppointmentStatus.Approved))
            return new TransitionResult(TransitionOutcome.InvalidChange,
                "Only pending or approved appointments can be updated.");
        if (NoteTooLong(note)) return NoteTooLongResult();

        var localStart = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Local);
        if (localStart <= DateTime.Now)
            return new TransitionResult(TransitionOutcome.InvalidChange, "Choose a date and time in the future.");

        var startUtc = localStart.ToUniversalTime();
        var endUtc = startUtc + (appointment.EndUtc - appointment.StartUtc);

        // Moving an Approved appointment needs the serializable overlap check; a Pending one has none.
        if (appointment.Status == AppointmentStatus.Approved)
            return await RunSerializableAsync(() => MoveAsync(appointment, providerId, localStart, startUtc, endUtc, note, checkOverlap: true));

        return await MoveAsync(appointment, providerId, localStart, startUtc, endUtc, note, checkOverlap: false);
    }

    // Applies the new time and note, tells the Client and saves (inside the caller transaction, if there is one).
    private async Task<TransitionResult> MoveAsync(Appointment appointment, string providerId, DateTime localStart,
        DateTime startUtc, DateTime endUtc, string? note, bool checkOverlap)
    {
        // An Approved appointment must not move onto another Approved one.
        if (checkOverlap)
        {
            var conflict = await FindConflictAsync(providerId, startUtc, endUtc, appointment.Id);
            if (conflict is not null)
                return new TransitionResult(TransitionOutcome.Conflict, ConflictMessage(conflict));
        }

        // Tell the Client the new date and time.
        var providerName = await NameOfAsync(providerId, "your provider");
        var message = $"Your appointment with {providerName} was moved to {localStart:dd MMM yyyy} at {localStart:HH:mm}.";

        appointment.StartUtc = startUtc;
        appointment.EndUtc = endUtc;
        if (note is not null)
            appointment.ProviderNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

        return await CommitAsync(providerId, "AppointmentUpdated", appointment.Id, appointment.ClientId, message, clearReminders: true);
    }

    // True if the provider already has an Approved appointment that overlaps start to end.
    // One EXISTS query: no row data is read.
    public async Task<bool> HasOverlapAsync(string providerId, DateTime startUtc, DateTime endUtc, int? excludeId = null)
    {
        CheckRange(startUtc, endUtc);
        return await ApprovedOverlapping(providerId, startUtc, endUtc, excludeId).AnyAsync();
    }

    // The Approved appointment that overlaps start to end, or null if there is none.
    // Overlap rule (Appendix C.1): A.start < B.end and A.end > B.start, so back-to-back is allowed.
    // excludeId skips one appointment, so an appointment never conflicts with itself.
    // Only the time range and ids are selected, so the encrypted reason is never read.
    public async Task<Appointment?> FindConflictAsync(
        string providerId, DateTime startUtc, DateTime endUtc, int? excludeId = null)
    {
        CheckRange(startUtc, endUtc);
        return await ApprovedOverlapping(providerId, startUtc, endUtc, excludeId)
            .Select(a => new Appointment
            {
                Id = a.Id, ClientId = a.ClientId, ProviderId = a.ProviderId,
                StartUtc = a.StartUtc, EndUtc = a.EndUtc, Status = a.Status
            })
            .FirstOrDefaultAsync();
    }

    // Refuse a bad range before touching the database.
    private static void CheckRange(DateTime startUtc, DateTime endUtc)
    {
        if (startUtc >= endUtc)
            throw new ArgumentException("End time must be after the start time.");
    }

    // The one overlap predicate. Only Approved ones block (Pending, Rejected, Cancelled, Completed are ignored).
    private IQueryable<Appointment> ApprovedOverlapping(string providerId, DateTime startUtc, DateTime endUtc, int? excludeId) =>
        context.Appointments.AsNoTracking().Where(a =>
            a.ProviderId == providerId
            && a.Status == AppointmentStatus.Approved
            && (excludeId == null || a.Id != excludeId)
            && a.StartUtc < endUtc
            && a.EndUtc > startUtc);

    // Shared by Reject, Cancel and Complete: check the rules, set the status, keep the provider's note.
    private async Task<TransitionResult> ChangeStatusAsync(
        int appointmentId, string providerId, AppointmentStatus to, string action, string? note)
    {
        var appointment = await FindOwnedAsync(appointmentId, providerId);
        if (appointment is null) return Forbidden();
        if (!CanChange(appointment.Status, to)) return NotAllowed(appointment.Status, to);
        if (NoteTooLong(note)) return NoteTooLongResult();

        // D2 (the SRS is silent, this is our rule): Approved can be marked Completed only once it has started.
        if (to == AppointmentStatus.Completed && appointment.StartUtc > DateTime.UtcNow)
            return new TransitionResult(TransitionOutcome.InvalidChange,
                "An appointment can only be marked completed after it has started.");

        var message = await ClientMessageAsync(appointment, StatusWord(to));
        appointment.Status = to;
        if (!string.IsNullOrWhiteSpace(note)) appointment.ProviderNote = note.Trim();

        // A cancelled or completed appointment keeps no reminders.
        return await CommitAsync(providerId, action, appointment.Id, appointment.ClientId, message,
            clearReminders: to is AppointmentStatus.Cancelled or AppointmentStatus.Completed);
    }

    // The appointment, only if it belongs to this provider. A missing one and someone else's look the same.
    private Task<Appointment?> FindOwnedAsync(int appointmentId, string providerId) =>
        context.Appointments.FirstOrDefaultAsync(a => a.Id == appointmentId && a.ProviderId == providerId);

    // Saves the change, the notification and the audit entry in ONE transaction (REQ-FUNC-8.2).
    // userId is whoever made the change. notifyUserId is the other party, who gets the message.
    // If the notification, the reminder clean-up or the audit write fails, the change is undone and the user is told.
    // It joins the caller transaction when there is one (EF cannot start a second); otherwise it starts its own.
    private async Task<TransitionResult> CommitAsync(
        string userId, string action, int appointmentId, string notifyUserId, string message, bool clearReminders = false)
    {
        try
        {
            var joined = context.Database.CurrentTransaction;
            await using var own = joined is null ? await context.Database.BeginTransactionAsync() : null;
            var transaction = joined ?? own!;
            await context.SaveChangesAsync();

            // AddAsync saves by itself and returns Failed (instead of throwing) when it cannot.
            // Leaving here without Commit rolls the whole transaction back.
            if (await notifications.AddAsync(notifyUserId, NotificationType.Alert, message,
                    relatedType: "Appointment", relatedId: appointmentId) == AddResult.Failed)
                return CouldNotSave();

            // Moved, cancelled or completed: the old reminders go in the same transaction (REQ-FUNC-8.1, 8.3).
            if (clearReminders)
                await notifications.ClearAppointmentRemindersAsync(appointmentId);

            await audit.LogAsync(userId, action, $"Appointment {appointmentId}");
            await transaction.CommitAsync();
            return Done();
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            context.ChangeTracker.Clear();   // the failed attempt's entities must not be reused
            return CouldNotSave();
        }
    }

    // Runs the body in a Serializable transaction that CommitAsync joins. A deadlock or save error becomes a friendly result.
    private async Task<TransitionResult> RunSerializableAsync(Func<Task<TransitionResult>> body)
    {
        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var result = await body();
            if (!result.Succeeded) context.ChangeTracker.Clear();
            return result;
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            context.ChangeTracker.Clear();
            return CouldNotSave();
        }
    }

    // A save error, or SQL Server picking this request as the deadlock victim (error 1205).
    private static bool IsDatabaseFailure(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException!)
            if (e is DbUpdateException || e is SqlException { Number: 1205 }) return true;
        return false;
    }

    private static TransitionResult CouldNotSave() =>
        new(TransitionOutcome.InvalidChange, "The change could not be saved. Please try again.");

    // ProviderNote is nvarchar(500).
    private static bool NoteTooLong(string? note) => note?.Trim().Length > 500;

    private static TransitionResult NoteTooLongResult() =>
        new(TransitionOutcome.InvalidChange, "The note can be at most 500 characters.");

    // What the Client is told when the provider acts. The reason is never put in the message (it is private).
    private async Task<string> ClientMessageAsync(Appointment appointment, string what)
    {
        var providerName = await NameOfAsync(appointment.ProviderId, "your provider");
        var local = ToLocal(appointment.StartUtc);
        return $"Your appointment with {providerName} on {local:dd MMM yyyy} at {local:HH:mm} was {what}.";
    }

    // The word used in the message: approved, rejected, cancelled or completed.
    private static string StatusWord(AppointmentStatus status) => status.ToString().ToLowerInvariant();

    // Upcoming = Pending or Approved and not finished yet.
    private static bool IsUpcoming(AppointmentStatus status, DateTime endUtc, DateTime now) =>
        status is (AppointmentStatus.Pending or AppointmentStatus.Approved) && endUtc > now;

    // The Cancel button shows only if the status allows it and at least 2 hours are left (REQ-FUNC-6.5).
    private static bool CanCancelNow(AppointmentStatus status, DateTime startUtc, DateTime now) =>
        CanChange(status, AppointmentStatus.Cancelled) && startUtc - now >= MinimumCancelNotice;

    // The database keeps UTC, people read local time.
    private static DateTime ToLocal(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();

    // A user's full name, or the fallback if it is missing.
    private async Task<string> NameOfAsync(string userId, string fallback) =>
        await context.Users.Where(u => u.Id == userId).Select(u => u.FullName).FirstOrDefaultAsync() ?? fallback;

    private static TransitionResult Done() => new(TransitionOutcome.Done);

    private static TransitionResult Forbidden() => new(TransitionOutcome.Forbidden);

    private static TransitionResult NotAllowed(AppointmentStatus from, AppointmentStatus to) =>
        new(TransitionOutcome.InvalidChange, $"A {from} appointment cannot be changed to {to}.");

    // The blocking slot, in local time, for the message shown to the provider.
    private static string ConflictMessage(Appointment other)
    {
        var start = ToLocal(other.StartUtc);
        var end = ToLocal(other.EndUtc);
        return $"Time conflict: you already have an approved appointment on {start:dd MMM yyyy} from {start:HH:mm} to {end:HH:mm}.";
    }

    // True when the id belongs to an active user in the Trainer role.
    private Task<bool> IsActiveTrainerAsync(string userId) =>
        (from ur in context.UserRoles
         join r in context.Roles on ur.RoleId equals r.Id
         join u in context.Users on ur.UserId equals u.Id
         where ur.UserId == userId && r.Name == AppRoles.Trainer && u.IsActive
         select ur.UserId).AnyAsync();
}