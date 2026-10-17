using System.ComponentModel.DataAnnotations;
using HealthTrack.Models;

namespace HealthTrack.ViewModels;

/// <summary>Administrator form for a Trainer or Administrator account (REQ-FUNC-1.3). Role is limited to those two values.</summary>
public class CreateStaffViewModel : IValidatableObject
{
    [Required(ErrorMessage = "Enter the full name.")]
    [StringLength(100, ErrorMessage = "Full name can be at most 100 characters.")]
    [Display(Name = "Full name")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Enter the email address.")]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    [StringLength(256)]
    [Display(Name = "Email address")]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Select a role.")]
    [AllowedValues(AppRoles.Trainer, AppRoles.Administrator, ErrorMessage = "Select Trainer or Administrator.")]
    public string Role { get; set; } = AppRoles.Trainer;

    [StringLength(100, ErrorMessage = "Specialty can be at most 100 characters.")]
    public string? Specialty { get; set; }

    [Required(ErrorMessage = "Enter a temporary password.")]
    [RegularExpression(PasswordRules.Pattern, ErrorMessage = PasswordRules.ErrorMessage)]
    [DataType(DataType.Password)]
    [Display(Name = "Temporary password")]
    public string TemporaryPassword { get; set; } = string.Empty;

    /// <summary>Specialty is required only for Trainers; the browser mirrors this in validators.js (requiredwhen).</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Role == AppRoles.Trainer && string.IsNullOrWhiteSpace(Specialty))
        {
            yield return new ValidationResult("Enter the trainer's specialty.", [nameof(Specialty)]);
        }
    }
}
