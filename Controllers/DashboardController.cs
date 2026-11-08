using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>
/// Role dashboards (SRS 4.1); each is limited to its own role (REQ-NF-SEC-3.5). The Administrator and Client dashboards
/// are live (DashboardService); the Trainer one still uses sample data.
/// </summary>
[Authorize]
public class DashboardController(DashboardSample sample, DashboardService dashboards) : Controller
{
    [Authorize(Roles = AppRoles.Client)]
    public async Task<IActionResult> Client() =>
        await dashboards.GetClientAsync() is { } model ? View(model) : Forbid();

    // /Trainer/Dashboard is the URL the SRS 3.1 acceptance scenario uses; both reach this action. The canonical URL stays /Dashboard/Trainer (SRS 4.1).
    [Route("Dashboard/Trainer")]
    [Route("Trainer/Dashboard")]
    [Authorize(Roles = AppRoles.Trainer)]
    public IActionResult Trainer() => View(sample.Trainer);

    [Authorize(Roles = AppRoles.Administrator)]
    public async Task<IActionResult> Admin() =>
        await dashboards.GetAdminAsync() is { } model ? View(model) : Forbid();
}
