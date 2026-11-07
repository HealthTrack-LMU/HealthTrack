using HealthTrack.Models;

namespace HealthTrack.ViewModels;

// One row on the Client's appointments page. The time is in local time.
// CanCancel is true only for Pending or Approved with at least 2 hours to go.
public record ClientAppointmentRow(
    int Id,
    string ProviderName,
    DateTime StartLocal,
    int DurationMinutes,
    AppointmentStatus Status,
    bool CanCancel,
    string? ProviderNote);

// The Client's two lists: Upcoming (soonest first) and Past (newest first).
public record ClientAppointmentLists(
    IReadOnlyList<ClientAppointmentRow> Upcoming,
    IReadOnlyList<ClientAppointmentRow> Past);