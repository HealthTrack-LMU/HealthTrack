using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.AspNetCore.Identity;

namespace HealthTrack.Models;

/// <summary>Application account (Client, Trainer or Administrator) extending ASP.NET Core Identity (Appendix B.1).</summary>
public class ApplicationUser : IdentityUser
{
    [Required]
    [StringLength(100)]
    public string FullName { get; set; } = string.Empty;

    public DateOnly DateOfBirth { get; set; }

    [Required]
    [StringLength(20)]
    public string Gender { get; set; } = string.Empty;

    [Column(TypeName = "decimal(4,1)")]
    public decimal HeightCm { get; set; }

    [StringLength(100)]
    public string? Specialty { get; set; }

    [StringLength(450)]
    public string? TrainerId { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTime PrivacyConsentAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Reminder preferences (matching both existing names and view binding expectations)
    public bool WorkoutReminders { get; set; } = true;
    public bool MealReminders { get; set; } = true;
    public bool AppointmentReminders { get; set; } = true;

    // Aliases to seamlessly support Receive* property bindings in Manage.Index.cshtml
    [NotMapped]
    public bool ReceiveWorkoutReminders 
    { 
        get => WorkoutReminders; 
        set => WorkoutReminders = value; 
    }

    [NotMapped]
    public bool ReceiveMealReminders 
    { 
        get => MealReminders; 
        set => MealReminders = value; 
    }

    [NotMapped]
    public bool ReceiveAppointmentReminders 
    { 
        get => AppointmentReminders; 
        set => AppointmentReminders = value; 
    }

    // Navigation properties (relationships are configured in the DbContext subtask).
    public ApplicationUser? Trainer { get; set; }
    public ICollection<ApplicationUser> Clients { get; set; } = new List<ApplicationUser>();
}