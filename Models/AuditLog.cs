using System.ComponentModel.DataAnnotations;

namespace HealthTrack.Models;

/// <summary>Record of a login or key action (Appendix B.5).</summary>
public class AuditLog
{
    public int Id { get; set; }

    [StringLength(450)]
    public string? UserId { get; set; }

    [Required]
    [StringLength(100)]
    public string Action { get; set; } = string.Empty;

    [StringLength(300)]
    public string? Detail { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ApplicationUser? User { get; set; }
}
