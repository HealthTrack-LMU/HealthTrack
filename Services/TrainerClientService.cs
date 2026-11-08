using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

/// <summary>What happened when the Trainer asked for a client detail page.</summary>
public enum TrainerClientOutcome { Ok, Forbidden, AuditFailed }

/// <summary>The detail page data, or why there is none. Detail is null unless Outcome is Ok.</summary>
public sealed record TrainerClientResult(TrainerClientOutcome Outcome, TrainerClientDetailViewModel? Detail);

/// <summary>
/// The Trainer's read-only client detail page (REQ-FUNC-3.3, BR-03). It checks the Trainer is assigned to the Client,
/// records the view in the audit log BEFORE reading any data (REQ-NF-SEC-3.10, fail closed), then returns the header
/// figures, the three paged lists (decrypted here, never in the controller) and this Trainer's feedback history.
/// </summary>
public sealed class TrainerClientService(
    ApplicationDbContext context,
    IAccessScopeService scope,
    IAuditService audit,
    ProgressService progress,
    FeedbackService feedback,
    PlanService plans,
    IEncryptionService encryption,
    TimeProvider time,
    ILogger<TrainerClientService> logger)
{
    private const string Unavailable = "Unavailable";
    private const string Blank = "—";
    private const string ViewedAction = "TrainerViewedClient";

    // Paging inside a visit adds no audit row: a request for page 2+ is only audited when there was no view in this window.
    private static readonly TimeSpan VisitWindow = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Builds the detail page. Forbidden for anyone who is not this Client's assigned Trainer (missing and unassigned look
    /// the same). AuditFailed (and no data) when the audit row cannot be written. Each page load writes one row; a request
    /// for a later page of a list, made while a recent view exists, writes none, but a deep link to page 2 with no recent
    /// view is still audited, so no entry point to the data is unaudited.
    /// </summary>
    public async Task<TrainerClientResult> GetDetailAsync(string clientId, int workoutPage, int mealPage, int measurementPage)
    {
        if (!scope.IsTrainer || scope.UserId is not { } trainerId || !await scope.CanAccessClientAsync(clientId))
        {
            return new TrainerClientResult(TrainerClientOutcome.Forbidden, null);
        }

        // Audit first. Record saves the whole context, so nothing else is staged yet.
        try
        {
            var paging = workoutPage > 1 || mealPage > 1 || measurementPage > 1;
            if (!paging || !await ViewedRecentlyAsync(trainerId, clientId))
            {
                await audit.Record(trainerId, clientId);
            }
        }
        catch (Exception ex) when (ex is DbUpdateException or SqlException or InvalidOperationException)
        {
            context.ChangeTracker.Clear();
            logger.LogError(ex, "The audit row for a Trainer viewing client {ClientId} could not be written; the page is not shown.", clientId);
            return new TrainerClientResult(TrainerClientOutcome.AuditFailed, null);
        }

        var client = await context.Users.AsNoTracking()
            .Where(u => u.Id == clientId)
            .Select(u => new { u.FullName, u.IsActive })
            .FirstOrDefaultAsync();
        if (client is null)
        {
            return new TrainerClientResult(TrainerClientOutcome.Forbidden, null);
        }

        // One query after another on the one context.
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var current = await progress.GetCurrentBmiAsync(clientId);
        var adherence = await progress.GetAdherenceAsync(clientId, today.AddDays(-6), today);
        var canPlan = await plans.CanPlanForAsync(clientId);
        var unreadable = 0;

        var workouts = await LogPaging.PageAsync(
            context.WorkoutLogs.AsNoTracking().Where(l => l.ClientId == clientId)
                .OrderByDescending(l => l.LogDate).ThenByDescending(l => l.Id)
                .Select(l => new { l.LogDate, l.ExerciseName, l.DurationMinutes, l.CaloriesBurned, l.NotesEnc }),
            workoutPage, null, null);

        var meals = await LogPaging.PageAsync(
            context.MealLogs.AsNoTracking().Where(l => l.ClientId == clientId)
                .OrderByDescending(l => l.LogDate).ThenByDescending(l => l.Id)
                .Select(l => new TrainerMealRow(l.LogDate, l.MealType, l.Description, l.Calories)),
            mealPage, null, null);

        var measurements = await LogPaging.PageAsync(
            context.HealthMeasurements.AsNoTracking().Where(m => m.ClientId == clientId)
                .OrderByDescending(m => m.MeasuredOn).ThenByDescending(m => m.Id)
                .Select(m => new { m.MeasuredOn, m.WeightKg, m.HeightCm, m.BloodPressureEnc, m.HeartRateEnc }),
            measurementPage, null, null);

        var history = await feedback.GetHistoryAsync(trainerId, clientId);

        // Notes, blood pressure and heart rate are decrypted here; an unreadable value shows "Unavailable" and never throws.
        string Show(string? stored)
        {
            if (string.IsNullOrEmpty(stored)) return Blank;
            if (encryption.TryDecrypt(stored, out var plain) && plain is not null) return plain;
            unreadable++;
            return Unavailable;
        }

        var workoutRows = workouts.Items.Select(l => new TrainerWorkoutRow(l.LogDate, l.ExerciseName, l.DurationMinutes, l.CaloriesBurned, Show(l.NotesEnc))).ToList();
        var measurementRows = measurements.Items.Select(m => new TrainerMeasurementRow(
            m.MeasuredOn, m.WeightKg, m.HeightCm, HealthMeasurement.CalculateBmi(m.WeightKg, m.HeightCm), Show(m.BloodPressureEnc), Show(m.HeartRateEnc))).ToList();

        if (unreadable > 0)
        {
            logger.LogWarning("{Count} stored value(s) of client {ClientId} could not be decrypted and show as Unavailable.", unreadable, clientId);
        }

        return new TrainerClientResult(TrainerClientOutcome.Ok, new TrainerClientDetailViewModel(
            clientId, client.FullName, client.IsActive,
            current?.WeightKg, current?.MeasuredOn, current?.Bmi, current?.Category,
            adherence.Percentage, adherence.Display, canPlan,
            new LogPage<TrainerWorkoutRow>(workoutRows, workouts.Page, workouts.Pages),
            new LogPage<TrainerMealRow>(meals.Items, meals.Page, meals.Pages),
            new LogPage<TrainerMeasurementRow>(measurementRows, measurements.Page, measurements.Pages),
            history));
    }

    // True when this Trainer already has a view row for this Client inside the visit window.
    private async Task<bool> ViewedRecentlyAsync(string trainerId, string clientId)
    {
        var since = time.GetUtcNow().UtcDateTime - VisitWindow;
        return await context.AuditLogs.AsNoTracking()
            .AnyAsync(a => a.UserId == trainerId && a.Action == ViewedAction && a.Detail == clientId && a.CreatedAt >= since);
    }
}
