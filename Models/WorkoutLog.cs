using System.ComponentModel.DataAnnotations;

namespace HealthTrack.Models;

/// <summary>A workout a Client has logged (Appendix B.4). Notes are stored encrypted.</summary>
public class WorkoutLog
{
    public int Id { get; set; }

    [Required]
    [StringLength(450)]
    public string ClientId { get; set; } = string.Empty;

    public int? WorkoutPlanItemId { get; set; }

    [Required]
    [StringLength(100)]
    public string ExerciseName { get; set; } = string.Empty;

    public DateOnly LogDate { get; set; }

    [Range(1, 600)]
    public int DurationMinutes { get; set; }

    [Range(0, 5000)]
    public int CaloriesBurned { get; set; }

    public string? NotesEnc { get; set; }

    public ApplicationUser Client { get; set; } = null!;
    public WorkoutPlanItem? WorkoutPlanItem { get; set; }
}
