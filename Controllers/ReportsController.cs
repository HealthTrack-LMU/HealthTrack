using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>
/// Reports for Trainers and Administrators (REQ-FUNC-7.4 to 7.6). Which data a caller gets is decided in ReportService from the
/// signed-in principal; the role attributes here are the first line of defence (BR-03, BR-08).
/// </summary>
[Authorize(Roles = $"{AppRoles.Trainer},{AppRoles.Administrator}")]
public class ReportsController(ReportService reports, TimeProvider time) : Controller
{
    [HttpGet]
    public IActionResult Index() =>
        User.IsInRole(AppRoles.Administrator) ? RedirectToAction(nameof(Routines)) : RedirectToAction(nameof(Performance));

    // Per-client figures: Trainers only, an Administrator never sees individual Clients (BR-08).
    [HttpGet]
    [Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> Performance(DateOnly? from, DateOnly? to)
    {
        var (period, error) = ResolvePeriod(from, to);
        if (error is not null)
        {
            return Rejected("Performance", new PerformanceReportViewModel { Period = Fallback(), Error = error });
        }

        return View(new PerformanceReportViewModel { Period = period!, Rows = await reports.GetClientPerformanceAsync(period!.From, period.To) });
    }

    [HttpGet]
    public async Task<IActionResult> Routines(DateOnly? from, DateOnly? to)
    {
        var (period, error) = ResolvePeriod(from, to);
        if (error is not null)
        {
            return Rejected("Routines", new RoutinesReportViewModel { Period = Fallback(), Error = error });
        }

        return View(new RoutinesReportViewModel { Period = period!, Report = await reports.GetPopularRoutinesAsync(period!.From, period.To) });
    }

    [HttpGet]
    [Authorize(Roles = AppRoles.Administrator)]
    public async Task<IActionResult> Engagement(DateOnly? from, DateOnly? to)
    {
        var (period, error) = ResolvePeriod(from, to);
        if (error is not null)
        {
            return Rejected("Engagement", new EngagementReportViewModel { Period = Fallback(), Error = error });
        }

        return View(new EngagementReportViewModel { Period = period!, Stats = await reports.GetEngagementAsync(period!.From, period.To) });
    }

    // Exports: same period rules as the pages; a bad period is a plain 400, no data gives a file with only the header row.
    [HttpGet]
    [Authorize(Roles = AppRoles.Trainer)]
    public async Task<IActionResult> ExportPerformanceCsv(DateOnly? from, DateOnly? to)
    {
        var (period, error) = ResolvePeriod(from, to);
        if (error is not null)
        {
            return BadRequest(error);
        }

        var rows = await reports.GetClientPerformanceAsync(period!.From, period.To);
        return CsvFile(ReportService.GenerateClientPerformanceCsv(rows), "ClientPerformance", period);
    }

    [HttpGet]
    public async Task<IActionResult> ExportRoutinesCsv(DateOnly? from, DateOnly? to)
    {
        var (period, error) = ResolvePeriod(from, to);
        if (error is not null)
        {
            return BadRequest(error);
        }

        var report = await reports.GetPopularRoutinesAsync(period!.From, period.To);
        return CsvFile(ReportService.GeneratePopularRoutinesCsv(report), "PopularRoutines", period);
    }

    [HttpGet]
    [Authorize(Roles = AppRoles.Administrator)]
    public async Task<IActionResult> ExportEngagementCsv(DateOnly? from, DateOnly? to)
    {
        var (period, error) = ResolvePeriod(from, to);
        if (error is not null)
        {
            return BadRequest(error);
        }

        var stats = await reports.GetEngagementAsync(period!.From, period.To);
        return CsvFile(ReportService.GenerateEngagementCsv(stats), "Engagement", period);
    }

    private FileContentResult CsvFile(byte[] bytes, string name, ReportPeriod period) =>
        File(bytes, "text/csv", $"{name}_{period.From:yyyyMMdd}_{period.To:yyyyMMdd}.csv");

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    // The default period, used to fill the filter when the requested one was rejected.
    private ReportPeriod Fallback() => ReportPeriod.Resolve(null, null, Today).Period!;

    // from/to are DateOnly? so garbage fails model binding; both kinds of problem end as a message, never a 500.
    private (ReportPeriod? Period, string? Error) ResolvePeriod(DateOnly? from, DateOnly? to) =>
        ModelState.IsValid
            ? ReportPeriod.Resolve(from, to, Today)
            : (null, "Enter the dates as valid dates, for example 2026-11-04.");

    // Same view, HTTP 400, a message and no data.
    private ViewResult Rejected(string view, object model)
    {
        Response.StatusCode = StatusCodes.Status400BadRequest;
        return View(view, model);
    }
}
