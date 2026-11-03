
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

// Result of a request: the saved appointment, or an error message to show on the form.
public sealed record RequestResult(Appointment? Appointment, string? Error)
{
    public bool Succeeded => Appointment is not null;
}

// Appointment rules: requesting, the overlap test, and later the status changes (BR-04, BR-05).
public class AppointmentService(
    ApplicationDbContext context,
    IEncryptionService encryption,
    NotificationService notifications)
{
    // A Client requests an appointment (REQ-FUNC-6.1, 6.2). It is saved as Pending and the provider is notified.
    public async Task<RequestResult> RequestAsync(string clientId, AppointmentRequestViewModel request)
    {
        // The provider must be an active Trainer, so a made-up id in the form is refused.
        if (!await IsActiveTrainerAsync(request.ProviderId))
            return new RequestResult(null, "Please choose a valid provider.");

        // The form time is local time, the database keeps UTC.
        var localStart = DateTime.SpecifyKind(request.Date!.Value.ToDateTime(request.Time!.Value), DateTimeKind.Local);
        var startUtc = localStart.ToUniversalTime();

        var appointment = new Appointment
        {
            ClientId = clientId,
            ProviderId = request.ProviderId,
            StartUtc = startUtc,
            EndUtc = startUtc.AddMinutes(request.DurationMinutes),
            ReasonEnc = encryption.Encrypt(request.Reason.Trim())!,   // the reason is stored encrypted
            Status = AppointmentStatus.Pending
        };
        context.Appointments.Add(appointment);
        await context.SaveChangesAsync();

        // Tell the provider about the new request.
        var clientName = await context.Users
            .Where(u => u.Id == clientId).Select(u => u.FullName).FirstOrDefaultAsync() ?? "A client";
        await notifications.AddAsync(request.ProviderId, NotificationType.Alert,
            $"{clientName} requested an appointment on {localStart:dd MMM yyyy} at {localStart:HH:mm}.");

        return new RequestResult(appointment, null);
    }

    // True if the provider already has an Approved appointment that overlaps start to end.
    // Overlap rule (Appendix C.1): A.start < B.end and A.end > B.start, so back-to-back is allowed.
    // excludeId skips one appointment, so an appointment never conflicts with itself.
    public async Task<bool> HasOverlapAsync(string providerId, DateTime startUtc, DateTime endUtc, int? excludeId = null)
    {
        // Refuse a bad range before touching the database.
        if (startUtc >= endUtc)
            throw new ArgumentException("End time must be after the start time.");

        // One query. Only Approved ones block (Pending, Rejected, Cancelled, Completed are ignored).
        return await context.Appointments.AnyAsync(a =>
            a.ProviderId == providerId
            && a.Status == AppointmentStatus.Approved
            && (excludeId == null || a.Id != excludeId)
            && a.StartUtc < endUtc
            && a.EndUtc > startUtc);
    }

    // True when the id belongs to an active user in the Trainer role.
    private Task<bool> IsActiveTrainerAsync(string userId) =>
        (from ur in context.UserRoles
         join r in context.Roles on ur.RoleId equals r.Id
         join u in context.Users on ur.UserId equals u.Id
         where ur.UserId == userId && r.Name == AppRoles.Trainer && u.IsActive
         select ur.UserId).AnyAsync();
}