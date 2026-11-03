using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

// Appointment rules: the overlap test now, status changes in the next subtask (BR-04, BR-05).
public class AppointmentService(ApplicationDbContext context)
{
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
}