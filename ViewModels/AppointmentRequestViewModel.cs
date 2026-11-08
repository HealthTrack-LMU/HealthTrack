using System.ComponentModel.DataAnnotations;

namespace HealthTrack.ViewModels;

// Form model for a Client's appointment request (REQ-FUNC-6.1).
public class AppointmentRequestViewModel : IValidatableObject
{
    [Required(ErrorMessage = "Please choose a provider.")]
    [Display(Name = "Provider")]
    public string ProviderId { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please choose a date.")]
    [DataType(DataType.Date)]
    public DateOnly? Date { get; set; }

    [Required(ErrorMessage = "Please choose a time.")]
    [DataType(DataType.Time)]
    public TimeOnly? Time { get; set; }

    // Only 30, 45 or 60 minutes are allowed.
    [Display(Name = "Duration")]
    [AllowedValues(30, 45, 60, ErrorMessage = "Duration must be 30, 45 or 60 minutes.")]
    public int DurationMinutes { get; set; } = 45;

    [Required(ErrorMessage = "Please tell the provider what you would like to discuss.")]
    [StringLength(500, ErrorMessage = "The reason can be at most 500 characters.")]
    public string Reason { get; set; } = string.Empty;

    // The date and time together must be in the future.
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Date is null || Time is null) yield break;   // the Required messages already cover this

        if (Date.Value.ToDateTime(Time.Value) <= DateTime.Now)
            yield return new ValidationResult("Choose a date and time in the future.", [nameof(Date)]);
    }
}