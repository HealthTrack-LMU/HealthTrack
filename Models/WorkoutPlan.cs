using System.ComponentModel.DataAnnotations;

namespace HealthTrack.Models;

/// <summary>Workout plan written by a Trainer for one Client (Appendix B.2).</summary>
public class WorkoutPlan : IValidatableObject
{
    public int Id { get; set; }

    [Required]
    [StringLength(450)]
    public string TrainerId { get; set; } = string.Empty;

    [Required]
    [StringLength(450)]
    public string ClientId { get; set; } = string.Empty;

    [Required]
    [StringLength(100)]
    public string Title { get; set; } = string.Empty;

    [StringLength(200)]
    public string? Goal { get; set; }

    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public bool IsActive { get; set; } = true;

    public ApplicationUser Trainer { get; set; } = null!;
    public ApplicationUser Client { get; set; } = null!;
    public ICollection<WorkoutPlanItem> Items { get; set; } = new List<WorkoutPlanItem>();

    /// <summary>EndDate must not be before StartDate (Appendix B.2).</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (EndDate < StartDate)
        {
            yield return new ValidationResult("End date must not be before the start date.", [nameof(EndDate)]);
        }
    }
}
