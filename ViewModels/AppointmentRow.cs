using HealthTrack.Models;

namespace HealthTrack.ViewModels;

// One appointment row on the Trainer's page (the reason is already decrypted).
public record AppointmentRow(
    int Id,
    string ClientName,
    DateTime StartLocal,
    int DurationMinutes,
    string Reason,
    AppointmentStatus Status,
    string? ProviderNote);