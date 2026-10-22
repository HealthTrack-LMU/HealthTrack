using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Controllers;

// Clients log weight, height, blood pressure and heart rate (REQ-FUNC-5.6, BR-07).
// Blood pressure and heart rate are stored encrypted. BMI is calculated by the model, never stored.
[Authorize(Roles = AppRoles.Client)]
public class MeasurementsController(
    ApplicationDbContext context,
    IAccessScopeService scope,
    IEncryptionService encryption) : Controller
{
    // Only the logged in client's measurements. Every action starts from this query.
    private IQueryable<HealthMeasurement> Mine =>
        scope.ScopeToCurrentUser(context.HealthMeasurements, m => m.ClientId);

    // History list, filtered by date range, newest first, 10 per page (REQ-FUNC-5.8),
    // with the encrypted values decrypted for the owner.
    [HttpGet]
    public async Task<IActionResult> Index(DateOnly? from, DateOnly? to, int page = 1)
    {
        var query = Mine.AsNoTracking();
        if (from is not null) query = query.Where(m => m.MeasuredOn >= from.Value);
        if (to is not null) query = query.Where(m => m.MeasuredOn <= to.Value);

        var items = await LogPaging.PageAsync(
            query.OrderByDescending(m => m.MeasuredOn).ThenByDescending(m => m.Id),
            ViewData, page, from, to);

        var rows = items.Select(m => new MeasurementRow(
            m.Id, m.MeasuredOn, m.WeightKg, m.HeightCm, m.Bmi,
            encryption.Decrypt(m.BloodPressureEnc) ?? "",
            encryption.Decrypt(m.HeartRateEnc) ?? "")).ToList();
        return View(rows);
    }

    // Height is pre-filled from the last reading so the client does not retype it.
    [HttpGet]
    public async Task<IActionResult> Create()
    {
        var last = await Mine.AsNoTracking()
            .OrderByDescending(m => m.MeasuredOn)
            .ThenByDescending(m => m.Id)
            .FirstOrDefaultAsync();
        return View("Form", new MeasurementViewModel { HeightCm = last?.HeightCm });
    }

    // Invalid form (for example weight 900) shows errors and saves nothing.
    [HttpPost]
    public async Task<IActionResult> Create(MeasurementViewModel model)
    {
        if (!ModelState.IsValid) return View("Form", model);

        // Only logged in clients reach here, so UserId is never null
        var measurement = new HealthMeasurement { ClientId = scope.UserId! };
        Apply(measurement, model);   // copy the values and encrypt blood pressure and heart rate
        context.HealthMeasurements.Add(measurement);
        await context.SaveChangesAsync();

        TempData["Success"] = "Measurement saved.";
        return RedirectToAction(nameof(Index));
    }

    // A measurement that is not mine (or does not exist) is forbidden.
    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var m = await Mine.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (m is null) return Forbid();

        var model = new MeasurementViewModel
        {
            Id = m.Id,
            MeasuredOn = m.MeasuredOn,
            WeightKg = m.WeightKg,
            HeightCm = m.HeightCm
        };

        // Blood pressure is stored as "120/80". Split it back into the two boxes.
        var bp = (encryption.Decrypt(m.BloodPressureEnc) ?? "").Split('/');
        if (bp.Length == 2 && int.TryParse(bp[0], out var systolic) && int.TryParse(bp[1], out var diastolic))
        {
            model.Systolic = systolic;
            model.Diastolic = diastolic;
        }

        if (int.TryParse(encryption.Decrypt(m.HeartRateEnc), out var heartRate))
        {
            model.RestingHeartRate = heartRate;
        }

        return View("Form", model);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, MeasurementViewModel model)
    {
        var m = await Mine.FirstOrDefaultAsync(x => x.Id == id);
        if (m is null) return Forbid();

        model.Id = id;
        if (!ModelState.IsValid) return View("Form", model);

        Apply(m, model);
        await context.SaveChangesAsync();

        TempData["Success"] = "Measurement updated.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id)
    {
        var m = await Mine.FirstOrDefaultAsync(x => x.Id == id);
        if (m is null) return Forbid();

        context.HealthMeasurements.Remove(m);
        await context.SaveChangesAsync();

        TempData["Success"] = "Measurement deleted.";
        return RedirectToAction(nameof(Index));
    }

    // Copies the form values onto the entity. Blood pressure and heart rate are encrypted (null when blank).
    private void Apply(HealthMeasurement m, MeasurementViewModel model)
    {
        m.MeasuredOn = model.MeasuredOn!.Value;
        m.WeightKg = model.WeightKg!.Value;
        m.HeightCm = model.HeightCm!.Value;
        m.BloodPressureEnc = model.Systolic.HasValue && model.Diastolic.HasValue
            ? encryption.Encrypt($"{model.Systolic}/{model.Diastolic}")
            : null;
        m.HeartRateEnc = model.RestingHeartRate.HasValue
            ? encryption.Encrypt(model.RestingHeartRate.Value.ToString())
            : null;
    }
}