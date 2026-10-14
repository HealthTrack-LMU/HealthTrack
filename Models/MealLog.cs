using System.ComponentModel.DataAnnotations;

namespace HealthTrack.Models;

/// <summary>A meal a Client has logged (Appendix B.4).</summary>
public class MealLog
{
    public int Id { get; set; }

    [Required]
    [StringLength(450)]
    public string ClientId { get; set; } = string.Empty;

    public int? DietPlanItemId { get; set; }
    public MealType MealType { get; set; }

    [Required]
    [StringLength(300)]
    public string Description { get; set; } = string.Empty;

    [Range(0, 5000)]
    public int Calories { get; set; }

    public DateOnly LogDate { get; set; }

    public ApplicationUser Client { get; set; } = null!;
    public DietPlanItem? DietPlanItem { get; set; }
}
