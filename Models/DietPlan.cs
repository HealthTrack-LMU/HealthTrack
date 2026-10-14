using System.ComponentModel.DataAnnotations;

namespace HealthTrack.Models;

/// <summary>Diet plan written by a Trainer for one Client (Appendix B.3).</summary>
public class DietPlan : IValidatableObject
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

    [Range(500, 6000)]
    public int DailyCalorieTarget { get; set; }

    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public bool IsActive { get; set; } = true;

    public ApplicationUser Trainer { get; set; } = null!;
    public ApplicationUser Client { get; set; } = null!;
    public ICollection<DietPlanItem> Items { get; set; } = new List<DietPlanItem>();

    /// <summary>EndDate must not be before StartDate.</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (EndDate < StartDate)
        {
            yield return new ValidationResult("End date must not be before the start date.", [nameof(EndDate)]);
        }
    }
}
