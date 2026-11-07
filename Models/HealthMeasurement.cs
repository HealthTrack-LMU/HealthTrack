using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace HealthTrack.Models;

/// <summary>A health measurement a Client has logged (Appendix B.4). Blood pressure and heart rate are stored encrypted.</summary>
public class HealthMeasurement
{
    public int Id { get; set; }

    [Required]
    [StringLength(450)]
    public string ClientId { get; set; } = string.Empty;

    public DateOnly MeasuredOn { get; set; }

    // Double bounds are deliberate: the int overload of Range truncates the decimal value (19.9 would read as 20).
    [Range(20.0, 500.0)]
    [Column(TypeName = "decimal(5,1)")]
    public decimal WeightKg { get; set; }

    [Range(50.0, 250.0)]
    [Column(TypeName = "decimal(4,1)")]
    public decimal HeightCm { get; set; }

    [StringLength(200)]
    public string? BloodPressureEnc { get; set; }

    [StringLength(200)]
    public string? HeartRateEnc { get; set; }

    public ApplicationUser Client { get; set; } = null!;

    /// <summary>The single BMI formula (BR-06, Appendix C.2): kg / (cm / 100)^2, one decimal, midpoints away from zero; 0 when height is not positive.</summary>
    public static decimal CalculateBmi(decimal weightKg, decimal heightCm)
    {
        if (heightCm <= 0)
        {
            return 0m;
        }

        var heightM = heightCm / 100m;
        return Math.Round(weightKg / (heightM * heightM), 1, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Body Mass Index = weight (kg) / height (m) squared, rounded to one decimal place with
    /// midpoints away from zero (BR-06, Appendix C.2). Computed, never stored; 0 when height is not positive.
    /// </summary>
    [NotMapped]
    public decimal Bmi => CalculateBmi(WeightKg, HeightCm);
}
