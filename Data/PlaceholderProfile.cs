using HealthTrack.Models;

namespace HealthTrack.Data;

/// <summary>
/// Neutral values for the required ApplicationUser profile fields that staff accounts created by the seeder or an
/// Administrator (REQ-FUNC-1.3) do not collect. One place, so both paths stay identical.
/// </summary>
public static class PlaceholderProfile
{
    /// <summary>Fills date of birth, gender, height and privacy consent time; leaves everything else untouched.</summary>
    public static void Apply(ApplicationUser user)
    {
        user.DateOfBirth = new DateOnly(1990, 1, 1);
        user.Gender = "Other";
        user.HeightCm = 170m;
        user.PrivacyConsentAt = DateTime.UtcNow;
    }
}
