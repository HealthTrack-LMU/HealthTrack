using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>
/// Sends Trainer feedback to an assigned Client (REQ-FUNC-3.4). Trainer-only (BR-08: no Administrator access). The Client
/// id comes from the route and the Trainer from the sign-in, never from the form. All rules live in FeedbackService.
/// </summary>
[Authorize(Roles = AppRoles.Trainer)]
[Route("Trainer/Client/{id}/Feedback")]
public class FeedbackController(FeedbackService feedback) : Controller
{
    /// <summary>
    /// Post-Redirect-Get: a success or a rejected form both redirect to the client page's feedback card. A rejected form
    /// carries its error and the entered text in TempData, so the POST itself never renders client data. A Client who is
    /// missing or not assigned gets the uniform 403.
    /// </summary>
    [HttpPost("")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Send(string id, SendFeedbackViewModel model)
    {
        var result = await feedback.SendAsync(id, model.Message);

        if (result.Outcome == ServiceOutcome.Forbidden)
        {
            return Forbid();
        }

        if (result.Succeeded)
        {
            TempData["StatusMessage"] = "Feedback sent.";
        }
        else
        {
            TempData["FeedbackError"] = result.Message;
            TempData["FeedbackDraft"] = model.Message;
        }

        return RedirectToAction("Client", "Trainer", new { id }, "feedback");
    }
}
