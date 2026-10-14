using System.ComponentModel.DataAnnotations;

namespace HealthTrack.Models;

/// <summary>A consultation request between a Client and a provider (Appendix B.5). Times are UTC; the reason is stored encrypted.</summary>
public class Appointment : IValidatableObject
{
    public int Id { get; set; }

    [Required]
    [StringLength(450)]
    public string ClientId { get; set; } = string.Empty;

    [Required]
    [StringLength(450)]
    public string ProviderId { get; set; } = string.Empty;

    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }

    [Required]
    public string ReasonEnc { get; set; } = string.Empty;

    public AppointmentStatus Status { get; set; } = AppointmentStatus.Pending;

    [StringLength(500)]
    public string? ProviderNote { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ApplicationUser Client { get; set; } = null!;
    public ApplicationUser Provider { get; set; } = null!;

    /// <summary>EndUtc must be after StartUtc (Appendix B.5, C.1).</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (EndUtc <= StartUtc)
        {
            yield return new ValidationResult("End time must be after the start time.", [nameof(EndUtc)]);
        }
    }
}
