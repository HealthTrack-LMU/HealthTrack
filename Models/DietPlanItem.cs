using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace HealthTrack.Models;

/// <summary>One meal row of a diet plan (Appendix B.3).</summary>
public class DietPlanItem
{
    public int Id { get; set; }
    public int DietPlanId { get; set; }
    public MealType MealType { get; set; }

    [Required]
    [StringLength(300)]
    public string Description { get; set; } = string.Empty;

    public int Calories { get; set; }

    [Column(TypeName = "decimal(5,1)")]
    public decimal? ProteinG { get; set; }

    [Column(TypeName = "decimal(5,1)")]
    public decimal? CarbsG { get; set; }

    [Column(TypeName = "decimal(5,1)")]
    public decimal? FatG { get; set; }

    public DietPlan DietPlan { get; set; } = null!;
}
