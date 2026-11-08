using HealthTrack.Models;

namespace HealthTrack.ViewModels;

// Small helper methods used by the views (Razor pages) of Components 5 and 6.
public static class PlanLists
{
    // Day names in the same order as the DayOfWeek enum: Sunday = 0 ... Saturday = 6.
    public static readonly string[] DayNames = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    // Full day name, e.g. Monday.
    public static string DayName(DayOfWeek day) => DayNames[(int)day];

    // Short day name for tables, e.g. Mon.
    public static string DayShort(DayOfWeek day) => DayNames[(int)day][..3];

    // BMI category from the calculated BMI value (WHO adult bands).
    public static string BmiCategory(decimal bmi) => bmi switch
    {
        <= 0m => "-",
        < 18.5m => "Underweight",
        < 25m => "Normal",
        < 30m => "Overweight",
        _ => "Obese"
    };

    // Chooses the coloured pill (from plans-logs.css) for an appointment status.
    public static string StatusBadge(AppointmentStatus status) => status switch
    {
        AppointmentStatus.Approved => "pill pill-success",    // green
        AppointmentStatus.Pending => "pill pill-warning",     // yellow
        AppointmentStatus.Completed => "pill pill-info",      // blue
        AppointmentStatus.Rejected => "pill pill-danger",     // red
        _ => "pill pill-muted"                                // grey (Cancelled)
    };
}