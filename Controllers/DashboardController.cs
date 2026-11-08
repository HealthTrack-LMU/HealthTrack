using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>
/// Role dashboards (SRS 4.1), all live (DashboardService); each is limited to its own role (REQ-NF-SEC-3.5).
/// The controller only picks the response: the service decides who may see what.
/// </summary>
[Authorize]
public class DashboardController(DashboardService dashboards) : Controller
{
    [Authorize(Roles = AppRoles.Client)]
    public async Task<IActionResult> Client() =>
        await dashboards.GetClientAsync() is { } model ? View(model) : Forbid();

    // /Trainer/Dashboard is the URL the SRS 3.1 acceptance scenario uses; both reach this action. The canonical URL stays /Dashboard/Trainer (SRS 4.1).
    [Route("Dashboard/Trainer")]
    [Route("Trainer/Dashboard")]
    [Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Trainer() =>
        await dashboards.GetTrainerAsync() is { } model ? View(model) : Forbid();

    [Authorize(Roles = AppRoles.Administrator)]
    public async Task<IActionResult> Admin() =>
        await dashboards.GetAdminAsync() is { } model ? View(model) : Forbid();
}
