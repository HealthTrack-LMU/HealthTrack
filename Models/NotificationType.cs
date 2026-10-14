namespace HealthTrack.Models;

/// <summary>Category of an in-app notification (Appendix B.5). Stored as tinyint.</summary>
public enum NotificationType : byte
{
    WorkoutReminder = 0,
    MealReminder = 1,
    AppointmentReminder = 2,
    Alert = 3
}
