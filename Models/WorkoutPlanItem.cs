using System.ComponentModel.DataAnnotations;

namespace HealthTrack.Models;

/// <summary>One exercise row of a workout plan (Appendix B.2).</summary>
public class WorkoutPlanItem
{
    public int Id { get; set; }
    public int WorkoutPlanId { get; set; }

    [Range(0, 6)]
    public DayOfWeek DayOfWeek { get; set; }

    [Required]
    [StringLength(100)]
    public string ExerciseName { get; set; } = string.Empty;

    public int? Sets { get; set; }
    public int? Reps { get; set; }
    public int? DurationMinutes { get; set; }

    [StringLength(500)]
    public string? Notes { get; set; }

    public WorkoutPlan WorkoutPlan { get; set; } = null!;
}
