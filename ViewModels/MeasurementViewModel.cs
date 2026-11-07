using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace HealthTrack.ViewModels;

// Form model for adding and editing a health measurement (REQ-FUNC-5.6, BR-07).
public class MeasurementViewModel : IValidatableObject
{
    [BindNever] public int Id { get; set; }   // comes from the route, never from the form

    // Date cannot be in the future. Defaults to today.
    [Required(ErrorMessage = "Please choose the measurement date.")]
    [DataType(DataType.Date)]
    [NotInFuture(ErrorMessage = "The measurement date cannot be in the future.")]
    [Display(Name = "Date")]
    public DateOnly? MeasuredOn { get; set; } = DateOnly.FromDateTime(DateTime.Today);

    // Weight must be 20 to 500 kg.
    [Required(ErrorMessage = "Enter your weight.")]
    [Range(20.0, 500.0, ErrorMessage = "Weight must be between 20 and 500 kg.")]
    [Display(Name = "Weight (kg)")]
    public decimal? WeightKg { get; set; }

    // Height must be 50 to 250 cm.
    [Required(ErrorMessage = "Enter your height.")]
    [Range(50.0, 250.0, ErrorMessage = "Height must be between 50 and 250 cm.")]
    [Display(Name = "Height (cm)")]
    public decimal? HeightCm { get; set; }

    // Blood pressure and heart rate are optional. The controller encrypts them before saving.
    [Range(70, 250, ErrorMessage = "Systolic pressure must be between 70 and 250.")]
    [Display(Name = "Systolic BP")]
    public int? Systolic { get; set; }

    [Range(40, 150, ErrorMessage = "Diastolic pressure must be between 40 and 150.")]
    [Display(Name = "Diastolic BP")]
    public int? Diastolic { get; set; }

    [Range(30, 220, ErrorMessage = "Resting heart rate must be between 30 and 220 bpm.")]
    [Display(Name = "Resting heart rate (bpm)")]
    public int? RestingHeartRate { get; set; }

    // Rules that look at more than one field.
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // Blood pressure needs both numbers, or neither.
        if (Systolic.HasValue != Diastolic.HasValue)
        {
            yield return new ValidationResult(
                "Enter both systolic and diastolic pressure, or neither.",
                [nameof(Systolic), nameof(Diastolic)]);
        }
        else if (Systolic.HasValue && Diastolic.HasValue && Systolic <= Diastolic)
        {
            yield return new ValidationResult(
                "Systolic pressure must be higher than diastolic pressure.",
                [nameof(Systolic)]);
        }
    }
}
// One row of the history list, with blood pressure and heart rate already decrypted.
public sealed record MeasurementRow(
    int Id, DateOnly MeasuredOn, decimal WeightKg, decimal HeightCm, decimal Bmi,
    string BloodPressure, string HeartRate);