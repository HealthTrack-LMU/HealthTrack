namespace HealthTrack.Models;

/// <summary>Role names used by Identity and by [Authorize(Roles = ...)] so no literals are repeated (BR-01).</summary>
public static class AppRoles
{
    public const string Client = "Client";
    public const string Trainer = "Trainer";
    public const string Administrator = "Administrator";
}
