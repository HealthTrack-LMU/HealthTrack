using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace HealthTrack.Controllers;

// Clients request appointments, see their upcoming and past ones and cancel them (REQ-FUNC-6.1, 6.5, 6.6).
// Trainers approve, reject, cancel and update them (REQ-FUNC-6.2 to 6.4).
[Authorize(Roles = $"{AppRoles.Client},{AppRoles.Trainer}")]
public class AppointmentsController(
    IAccessScopeService scope,
    AppointmentService appointments) : Controller
{
    // The Appointments page. The Trainer sees pending requests and the agenda, the Client sees Upcoming and Past.
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        if (scope.IsTrainer)
        {
            var lists = await appointments.GetProviderListsAsync(scope.UserId!);
            ViewBag.Pending = lists.Pending;
            ViewBag.Agenda = lists.Agenda;
        }
        else
        {
            await LoadProvidersAsync();
            ViewBag.Lists = await appointments.GetClientAppointmentsAsync(scope.UserId!);
        }

        return View();
    }

    [HttpGet]
    [Authorize(Roles = AppRoles.Client)]
    public async Task<IActionResult> Create()
    {
        await LoadProvidersAsync();
        return View("Form", new AppointmentRequestViewModel());
    }

    // Invalid form (for example a past date) shows errors and saves nothing.
    [HttpPost]
    [Authorize(Roles = AppRoles.Client)]
    public async Task<IActionResult> Create(AppointmentRequestViewModel model)
    {
        if (ModelState.IsValid)
        {
            // Only logged in clients reach here, so UserId is never null
            var result = await appointments.RequestAsync(scope.UserId!, model);
            if (result.Succeeded)
            {
                TempData["StatusMessage"] = "Appointment requested, waiting for approval.";
                return RedirectToAction(nameof(Index));
            }
            ModelState.AddModelError(nameof(model.ProviderId), result.Error!);
        }

        await LoadProvidersAsync();
        return View("Form", model);
    }

    // ---- Provider actions (Trainer only). The service checks the appointment belongs to this provider. ----

    [HttpPost]
    [Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Approve(int id) =>
        Respond(await appointments.ApproveAsync(id, scope.UserId!), "Appointment approved.");

    [HttpPost]
    [Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Reject(int id, string? note) =>
        Respond(await appointments.RejectAsync(id, scope.UserId!, note), "Request rejected.");

    // Only after the appointment has started; the service refuses earlier (BR-05 and our D2 rule).
    [HttpPost]
    [Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Complete(int id) =>
        Respond(await appointments.CompleteAsync(id, scope.UserId!), "Appointment marked as completed.");

    // Moves an appointment to a new date and time, keeping its length. The note is optional.
    [HttpPost]
    [Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Update(int id, DateOnly date, TimeOnly time, string? note)
    {
        if (note is { Length: > 500 })
        {
            TempData["Error"] = "The note can be at most 500 characters.";
            return RedirectToAction(nameof(Index));
        }

        return Respond(await appointments.UpdateAsync(id, scope.UserId!, date, time, note), "Appointment updated.");
    }

    // Cancel is used by both roles. A Client can cancel only their own appointment, at least 2 hours before
    // the start (no note). A Trainer can cancel appointments where they are the provider, with an optional note.
    [HttpPost]
    public async Task<IActionResult> Cancel(int id, string? note)
    {
        var result = scope.IsClient
            ? await appointments.CancelAsClientAsync(id, scope.UserId!)
            : await appointments.CancelAsync(id, scope.UserId!, note);

        return Respond(result, "Appointment cancelled.");
    }

    // Turns the service result into a redirect. Forbidden gives the access denied page,
    // a time conflict goes to the red banner, anything else to a normal error message.
    private IActionResult Respond(TransitionResult result, string successMessage)
    {
        switch (result.Outcome)
        {
            case TransitionOutcome.Forbidden:
                return Forbid();
            case TransitionOutcome.Done:
                TempData["StatusMessage"] = successMessage;
                break;
            case TransitionOutcome.Conflict:
                TempData["Conflict"] = result.Message;
                break;
            default:
                TempData["Error"] = result.Message;
                break;
        }
        return RedirectToAction(nameof(Index));
    }

    // Fills the provider dropdown with the active Trainers.
    private async Task LoadProvidersAsync()
    {
        var providers = await appointments.GetProvidersAsync();
        ViewBag.Providers = providers.Select(p => new SelectListItem(p.DisplayName, p.Id)).ToList();
    }
}
