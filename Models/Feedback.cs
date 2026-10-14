using System.ComponentModel.DataAnnotations;

namespace HealthTrack.Models;

/// <summary>Feedback a Trainer wrote for a Client (Appendix B.5). The message is stored encrypted.</summary>
public class Feedback
{
    public int Id { get; set; }

    [Required]
    [StringLength(450)]
    public string TrainerId { get; set; } = string.Empty;

    [Required]
    [StringLength(450)]
    public string ClientId { get; set; } = string.Empty;

    [Required]
    public string MessageEnc { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ApplicationUser Trainer { get; set; } = null!;
    public ApplicationUser Client { get; set; } = null!;
}
