using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>
/// Trainer-only pages about one assigned Client (REQ-FUNC-3.2, BR-03). Administrators have no access (BR-08).
/// Ownership is checked first through IAccessScopeService; the controller holds no queries.
/// </summary>
[Authorize(Roles = AppRoles.Trainer)]
[Route("Trainer")]
public class TrainerController(IAccessScopeService scope) : Controller
{
    /// <summary>
    /// The client detail page. A Client who is missing, not a Client, or not assigned to this Trainer all give the same
    /// 403 Access Denied, so ids cannot be probed. The real page arrives in the next stage; until then an allowed
    /// request shows the placeholder, which carries no client data.
    /// </summary>
    [HttpGet("Client/{id}")]
    public async Task<IActionResult> Client(string id)
    {
        if (!await scope.CanAccessClientAsync(id))
        {
            return Forbid();
        }

        ViewData["Title"] = "Client detail";
        return View("~/Views/ComingSoon/Index.cshtml");
    }
}
