using System.ComponentModel.DataAnnotations;

namespace HealthTrack.Models;

/// <summary>In-app reminder or alert for a user (Appendix B.5).</summary>
public class Notification
{
    public int Id { get; set; }

    [Required]
    [StringLength(450)]
    public string UserId { get; set; } = string.Empty;

    public NotificationType Type { get; set; }

    [Required]
    [StringLength(300)]
    public string Message { get; set; } = string.Empty;

    [StringLength(30)]
    public string? RelatedType { get; set; }

    public int? RelatedId { get; set; }

    [StringLength(100)]
    public string? ReminderKey { get; set; }

    public bool IsRead { get; set; } = false;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ApplicationUser User { get; set; } = null!;
}
