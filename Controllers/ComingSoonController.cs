using HealthTrack.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>
/// UI-only stand-ins for sidebar targets whose components are not built yet, so navigation never 404s.
/// Roles mirror the layout navigation (SRS 4.1); delete an action when its real controller arrives.
/// </summary>
public class ComingSoonController : Controller
{
    [HttpGet("/WorkoutPlans"), Authorize(Roles = $"{AppRoles.Client},{AppRoles.Trainer}")]
    public IActionResult WorkoutPlans() => Soon("Workout plans", "plans");

    [HttpGet("/WorkoutLogs"), Authorize(Roles = AppRoles.Client)]
    public IActionResult WorkoutLogs() => Soon("My logs", "logs");

    [HttpGet("/Appointments"), Authorize(Roles = $"{AppRoles.Client},{AppRoles.Trainer}")]
    public IActionResult Appointments() => Soon("Appointments", "appointments");

    [HttpGet("/Progress"), Authorize(Roles = AppRoles.Client)]
    public IActionResult Progress() => Soon("Progress", "progress");

    [HttpGet("/Reports"), Authorize(Roles = $"{AppRoles.Trainer},{AppRoles.Administrator}")]
    public IActionResult Reports() => Soon("Reports", "reports");

    [HttpGet("/Notifications"), Authorize]
    public IActionResult Notifications() => Soon("Notifications", "bell");

    [HttpGet("/Admin/Users"), Authorize(Roles = AppRoles.Administrator)]
    public IActionResult AdminUsers() => Soon("Users", "clients");

    private IActionResult Soon(string title, string icon)
    {
        ViewData["Title"] = title;
        ViewData["Icon"] = icon;
        return View("Index");
    }
}
