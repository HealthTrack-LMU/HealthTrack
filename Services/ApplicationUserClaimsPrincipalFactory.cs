using System.Security.Claims;
using HealthTrack.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace HealthTrack.Services;

/// <summary>Adds the "FullName" claim at sign-in so the layout can show the user's name without a database query.</summary>
public class ApplicationUserClaimsPrincipalFactory(
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole> roleManager,
    IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>(userManager, roleManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim("FullName", user.FullName));
        return identity;
    }
}
