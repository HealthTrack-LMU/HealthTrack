namespace HealthTrack.Models;

/// <summary>Lifecycle states of an appointment (BR-05). Stored as tinyint.</summary>
public enum AppointmentStatus : byte
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
    Cancelled = 3,
    Completed = 4
}
