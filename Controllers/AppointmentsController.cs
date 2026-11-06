using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Controllers;

// Clients request appointments, see their upcoming and past ones and cancel them (REQ-FUNC-6.1, 6.5, 6.6).
// Trainers approve, reject, cancel and update them (REQ-FUNC-6.2 to 6.4).
[Authorize(Roles = $"{AppRoles.Client},{AppRoles.Trainer}")]
public class AppointmentsController(
    ApplicationDbContext context,
    IAccessScopeService scope,
    IEncryptionService encryption,
    AppointmentService appointments) : Controller
{
    // The Appointments page. The Trainer sees pending requests and the agenda, the Client sees Upcoming and Past.
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        if (scope.IsTrainer)
        {
            await LoadProviderListsAsync();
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
                TempData["Success"] = "Appointment requested, waiting for approval.";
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
    public async Task<IActionResult> Reject(int id) =>
        Respond(await appointments.RejectAsync(id, scope.UserId!), "Request rejected.");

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
    // the start. A Trainer can cancel appointments where they are the provider.
    [HttpPost]
    public async Task<IActionResult> Cancel(int id)
    {
        var result = scope.IsClient
            ? await appointments.CancelAsClientAsync(id, scope.UserId!)
            : await appointments.CancelAsync(id, scope.UserId!);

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
                TempData["Success"] = successMessage;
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

    // Pending requests, and approved appointments that have not ended yet (the agenda).
    private async Task LoadProviderListsAsync()
    {
        var me = scope.UserId!;
        var now = DateTime.UtcNow;

        var pending = await context.Appointments.AsNoTracking()
            .Where(a => a.ProviderId == me && a.Status == AppointmentStatus.Pending && a.EndUtc > now)
            .OrderBy(a => a.StartUtc)
            .Select(a => new { a.Id, a.Client.FullName, a.StartUtc, a.EndUtc, a.ReasonEnc, a.Status, a.ProviderNote })
            .ToListAsync();

        var agenda = await context.Appointments.AsNoTracking()
            .Where(a => a.ProviderId == me && a.Status == AppointmentStatus.Approved && a.EndUtc > now)
            .OrderBy(a => a.StartUtc)
            .Select(a => new { a.Id, a.Client.FullName, a.StartUtc, a.EndUtc, a.ReasonEnc, a.Status, a.ProviderNote })
            .ToListAsync();

        ViewBag.Pending = pending.Select(ToRow).ToList();
        ViewBag.Agenda = agenda.Select(ToRow).ToList();

        AppointmentRow ToRow(dynamic a) => new(
            a.Id, a.FullName, DateTime.SpecifyKind(a.StartUtc, DateTimeKind.Utc).ToLocalTime(),
            (int)(a.EndUtc - a.StartUtc).TotalMinutes, encryption.Decrypt(a.ReasonEnc), a.Status, a.ProviderNote);
    }

    // Fills the provider dropdown: active Trainers (a healthcare professional is a Trainer with a specialty).
    private async Task LoadProvidersAsync()
    {
        var trainers = await (
            from ur in context.UserRoles
            join r in context.Roles on ur.RoleId equals r.Id
            join u in context.Users on ur.UserId equals u.Id
            where r.Name == AppRoles.Trainer && u.IsActive
            orderby u.FullName
            select new { u.Id, u.FullName, u.Specialty }).AsNoTracking().ToListAsync();

        ViewBag.Providers = trainers.Select(t => new SelectListItem(
            string.IsNullOrWhiteSpace(t.Specialty) ? t.FullName : $"{t.FullName}, {t.Specialty}",
            t.Id)).ToList();
    }
}