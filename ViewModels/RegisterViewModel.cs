using System.ComponentModel.DataAnnotations;

namespace HealthTrack.ViewModels;

/// <summary>Public registration form (REQ-FUNC-1.1). Deliberately has no Role property: registration always creates a Client (BR-01).</summary>
public class RegisterViewModel
{
    [Required(ErrorMessage = "Enter your full name.")]
    [StringLength(100, ErrorMessage = "Full name can be at most 100 characters.")]
    [Display(Name = "Full name")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Enter your email address.")]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    [StringLength(256)]
    [Display(Name = "Email address")]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Enter a password.")]
    [RegularExpression(PasswordRules.Pattern, ErrorMessage = PasswordRules.ErrorMessage)]
    [DataType(DataType.Password)]
    public string Password { get; set; } = string.Empty;

    [Required(ErrorMessage = "Repeat your password.")]
    [Compare(nameof(Password), ErrorMessage = "Passwords don't match.")]
    [DataType(DataType.Password)]
    [Display(Name = "Confirm password")]
    public string ConfirmPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "Enter your date of birth.")]
    [NotInFuture]
    [DataType(DataType.Date)]
    [Display(Name = "Date of birth")]
    public DateOnly? DateOfBirth { get; set; }

    [Required(ErrorMessage = "Select your gender.")]
    [AllowedValues("Female", "Male", "Non-binary", "Prefer not to say", ErrorMessage = "Select a gender from the list.")]
    public string Gender { get; set; } = string.Empty;

    [Required(ErrorMessage = "Enter your height.")]
    [Range(50.0, 250.0, ErrorMessage = "Height must be between 50 and 250 cm.")]
    [Display(Name = "Height (cm)")]
    public decimal? HeightCm { get; set; }

    [MustBeTrue]
    [Display(Name = "Privacy consent")]
    public bool PrivacyConsent { get; set; }
}
