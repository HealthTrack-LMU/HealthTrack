using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>Role dashboards (SRS 4.1), fed by sample data for now; each is limited to its own role (REQ-NF-SEC-3.5).</summary>
[Authorize]
public class DashboardController(DashboardSample sample) : Controller
{
    [Authorize(Roles = AppRoles.Client)]
    public IActionResult Client() => View(sample.Client);

    // /Trainer/Dashboard is the URL the SRS 3.1 acceptance scenario uses; both reach this action. The canonical URL stays /Dashboard/Trainer (SRS 4.1).
    [Route("Dashboard/Trainer")]
    [Route("Trainer/Dashboard")]
    [Authorize(Roles = AppRoles.Trainer)]
    public IActionResult Trainer() => View(sample.Trainer);

    [Authorize(Roles = AppRoles.Administrator)]
    public IActionResult Admin() => View(sample.Admin);
}
