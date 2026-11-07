using System.ComponentModel.DataAnnotations;

namespace HealthTrack.ViewModels;

/// <summary>The three reminder switches on /Manage (REQ-FUNC-8.5). Nothing else can be posted through this form.</summary>
public class ReminderSettingsViewModel
{
    [Display(Name = "Workout reminders")]
    public bool WorkoutReminders { get; set; } = true;

    [Display(Name = "Meal reminders")]
    public bool MealReminders { get; set; } = true;

    [Display(Name = "Appointment reminders")]
    public bool AppointmentReminders { get; set; } = true;
}
