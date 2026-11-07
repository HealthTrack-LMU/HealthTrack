using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

// Clients log weight, height, blood pressure and heart rate (REQ-FUNC-5.6, BR-07).
// Blood pressure and heart rate are stored encrypted by LogService. BMI is calculated by the model, never stored.
[Authorize(Roles = AppRoles.Client)]
public class MeasurementsController(LogService logs) : Controller
{
    // History list, filtered by date range, newest first, 10 per page (REQ-FUNC-5.8).
    [HttpGet]
    public async Task<IActionResult> Index(DateOnly? from, DateOnly? to, int page = 1)
    {
        var paged = await logs.ListMeasurementsAsync(from, to, page);
        ViewData["Page"] = paged.Page;       // the shared pager and filter partials read these
        ViewData["Pages"] = paged.Pages;
        ViewData["From"] = paged.From;
        ViewData["To"] = paged.To;
        return View(paged.Items);
    }

    // Height is pre-filled from the last reading so the client does not retype it.
    [HttpGet]
    public async Task<IActionResult> Create() => View("Form", await logs.NewMeasurementAsync());

    // Invalid form (for example weight 900) shows errors and saves nothing.
    [HttpPost]
    public async Task<IActionResult> Create(MeasurementViewModel model)
    {
        if (!ModelState.IsValid) return View("Form", model);

        var result = await logs.CreateMeasurementAsync(model);
        if (!result.Succeeded) return ShowFormError(result, model);

        TempData["StatusMessage"] = "Measurement saved.";
        return RedirectToAction(nameof(Index));
    }

    // A measurement that is not mine (or does not exist) is forbidden.
    [HttpGet]
    public async Task<IActionResult> Edit(int id, DateOnly? from, DateOnly? to, int page = 1)
    {
        KeepFilter(from, to, page);
        var model = await logs.GetMeasurementForEditAsync(id);
        return model is null ? Forbid() : View("Form", model);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, MeasurementViewModel model, DateOnly? from, DateOnly? to, int page = 1)
    {
        KeepFilter(from, to, page);
        if (await logs.GetMeasurementForEditAsync(id) is null) return Forbid();

        model.Id = id;
        if (!ModelState.IsValid) return View("Form", model);

        var result = await logs.UpdateMeasurementAsync(id, model);
        if (!result.Succeeded) return ShowFormError(result, model);

        TempData["StatusMessage"] = "Measurement updated.";
        return BackToList(from, to, page);
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id, DateOnly? from, DateOnly? to, int page = 1)
    {
        var result = await logs.DeleteMeasurementAsync(id);
        if (result.Outcome == ServiceOutcome.Forbidden) return Forbid();
        if (!result.Succeeded)
        {
            TempData["ErrorMessage"] = result.Message;
            return BackToList(from, to, page);
        }

        TempData["StatusMessage"] = "Measurement deleted.";
        return BackToList(from, to, page);
    }

    // Remembers the list filter the user came from (dates and page numbers only, never a URL),
    // so the form and the redirect can take them back to the same list. Bad values count as "no filter".
    private void KeepFilter(DateOnly? from, DateOnly? to, int page)
    {
        ModelState.Remove(nameof(from));
        ModelState.Remove(nameof(to));
        ModelState.Remove(nameof(page));
        ViewData["From"] = from;
        ViewData["To"] = to;
        ViewData["Page"] = page;
    }

    // Back to the list with the same filter and page.
    private RedirectToActionResult BackToList(DateOnly? from, DateOnly? to, int page) =>
        RedirectToAction(nameof(Index), new
        {
            from = from?.ToString("yyyy-MM-dd"),
            to = to?.ToString("yyyy-MM-dd"),
            page = page > 1 ? page : (int?)null
        });

    // Maps a failed save to the response: Forbid, or the form again with the message and the user's input.
    private IActionResult ShowFormError(ServiceResult result, MeasurementViewModel model)
    {
        if (result.Outcome == ServiceOutcome.Forbidden) return Forbid();
        ModelState.AddModelError(result.Field ?? string.Empty, result.Message!);
        return View("Form", model);
    }
}
