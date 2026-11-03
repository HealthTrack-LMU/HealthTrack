using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Controllers;

// Clients request appointments (REQ-FUNC-6.1). The approve/cancel actions and the lists come in later subtasks.
[Authorize(Roles = $"{AppRoles.Client},{AppRoles.Trainer}")]
public class AppointmentsController(
    ApplicationDbContext context,
    IAccessScopeService scope,
    AppointmentService appointments) : Controller
{
    // The Appointments page. The Client sees the request button, lists are added in a later subtask.
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        await LoadProvidersAsync();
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