using System.Security.Claims;

namespace HealthTrack.Models;

/// <summary>Maps a role to its dashboard URL (SRS 4.1, REQ-FUNC-1.7) so login, home and later stages share one rule.</summary>
public static class DashboardRoutes
{
    public const string Client = "/Dashboard/Client";
    public const string Trainer = "/Dashboard/Trainer";
    public const string Admin = "/Dashboard/Admin";

    /// <summary>Dashboard of the highest-privilege role in the list; "/" when none matches.</summary>
    public static string For(IEnumerable<string> roles)
    {
        var set = roles.ToHashSet();
        if (set.Contains(AppRoles.Administrator))
        {
            return Admin;
        }

        if (set.Contains(AppRoles.Trainer))
        {
            return Trainer;
        }

        return set.Contains(AppRoles.Client) ? Client : "/";
    }

    /// <summary>Dashboard for the roles carried by a signed-in principal.</summary>
    public static string For(ClaimsPrincipal user) =>
        For(user.FindAll(ClaimTypes.Role).Select(c => c.Value));
}
