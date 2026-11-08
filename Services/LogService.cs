using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

// Workout log, meal log and measurement rules (REQ-FUNC-5.5 to 5.9): every query starts from the
// signed-in client's own rows (BR-02), notes, blood pressure and heart rate are encrypted here
// (REQ-NF-SEC-3.3), and database failures come back as friendly messages (REQ-NF-RELY-5.5).
public class LogService(
    ApplicationDbContext context,
    IAccessScopeService scope,
    IEncryptionService encryption)
{
    private const string WorkoutPlanItemError = "Choose one of today's plan items.";
    private const string MealPlanItemError = "Choose one of your active diet plan items.";

    // Only the logged in client's rows.
    private IQueryable<WorkoutLog> MyWorkouts => scope.ScopeToCurrentUser(context.WorkoutLogs, l => l.ClientId);
    private IQueryable<MealLog> MyMeals => scope.ScopeToCurrentUser(context.MealLogs, l => l.ClientId);
    private IQueryable<HealthMeasurement> MyMeasurements =>
        scope.ScopeToCurrentUser(context.HealthMeasurements, m => m.ClientId);

    // ---- Workout logs ----

    // My workout logs in the date range, newest first, 10 per page (REQ-FUNC-5.8).
    public Task<PagedResult<WorkoutLog>> ListWorkoutsAsync(DateOnly? from, DateOnly? to, int page)
    {
        var query = MyWorkouts.AsNoTracking();
        if (from is not null) query = query.Where(l => l.LogDate >= from.Value);
        if (to is not null) query = query.Where(l => l.LogDate <= to.Value);
        return LogPaging.PageAsync(query.OrderByDescending(l => l.LogDate).ThenByDescending(l => l.Id), page, from, to);
    }

    // Today's plan items for the link dropdown (REQ-FUNC-5.9). When editing, the log's current link stays listed.
    public async Task<List<SelectListItem>> GetWorkoutPlanItemsAsync(int? logId = null)
    {
        int? keepId = null;
        if (logId is not null)
            keepId = await MyWorkouts.AsNoTracking().Where(l => l.Id == logId).Select(l => l.WorkoutPlanItemId).FirstOrDefaultAsync();
        return await PlanLinks.WorkoutItemsAsync(context, scope.UserId!, DateOnly.FromDateTime(DateTime.Today), keepId);
    }

    // A new-workout form for a dashboard quick-log link: filled from the plan item, but ONLY when the id is in the offered list
    // (today's items of this client's active plans). Any other id gives the normal blank form, so ids cannot be probed.
    public async Task<WorkoutLogViewModel> PrefillWorkoutAsync(int? workoutPlanItemId, List<SelectListItem> offered)
    {
        if (workoutPlanItemId is not { } itemId || !offered.Any(o => o.Value == itemId.ToString()))
            return new WorkoutLogViewModel();

        var item = await context.WorkoutPlanItems.AsNoTracking()
            .Where(i => i.Id == itemId && i.WorkoutPlan.ClientId == scope.UserId)
            .Select(i => new { i.ExerciseName, i.DurationMinutes })
            .FirstOrDefaultAsync();
        if (item is null) return new WorkoutLogViewModel();

        return new WorkoutLogViewModel { WorkoutPlanItemId = itemId, ExerciseName = item.ExerciseName, DurationMinutes = item.DurationMinutes };
    }

    // The same for a new meal: meal type, description and calories come from the diet plan item, only when it is offered.
    public async Task<MealLogViewModel> PrefillMealAsync(int? dietPlanItemId, List<SelectListItem> offered)
    {
        if (dietPlanItemId is not { } itemId || !offered.Any(o => o.Value == itemId.ToString()))
            return new MealLogViewModel();

        var item = await context.DietPlanItems.AsNoTracking()
            .Where(i => i.Id == itemId && i.DietPlan.ClientId == scope.UserId)
            .Select(i => new { i.MealType, i.Description, i.Calories })
            .FirstOrDefaultAsync();
        if (item is null) return new MealLogViewModel();

        return new MealLogViewModel { DietPlanItemId = itemId, MealType = item.MealType, Description = item.Description, Calories = item.Calories };
    }

    // Error text when the chosen item is not one of the offered ones, otherwise null.
    public string? CheckWorkoutPlanItem(List<SelectListItem> offered, int? chosenId) =>
        PlanLinks.IsOffered(offered, chosenId) ? null : WorkoutPlanItemError;

    // The log as a form model (notes decrypted), or null when it is not mine or does not exist.
    public async Task<WorkoutLogViewModel?> GetWorkoutForEditAsync(int id)
    {
        var log = await MyWorkouts.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return null;

        return new WorkoutLogViewModel
        {
            Id = log.Id,
            LogDate = log.LogDate,
            ExerciseName = log.ExerciseName,
            DurationMinutes = log.DurationMinutes,
            CaloriesBurned = log.CaloriesBurned,
            WorkoutPlanItemId = log.WorkoutPlanItemId,
            Notes = encryption.Decrypt(log.NotesEnc)
        };
    }

    public async Task<ServiceResult> CreateWorkoutAsync(WorkoutLogViewModel model)
    {
        var offered = await GetWorkoutPlanItemsAsync();
        if (CheckWorkoutPlanItem(offered, model.WorkoutPlanItemId) is { } error)
            return ServiceResult.Invalid(nameof(model.WorkoutPlanItemId), error);

        var log = new WorkoutLog { ClientId = scope.UserId! };
        ApplyWorkout(log, model);
        context.WorkoutLogs.Add(log);
        return await SaveAsync("The workout could not be saved. Please try again.", concurrencyMeansGone: false);
    }

    public async Task<ServiceResult> UpdateWorkoutAsync(int id, WorkoutLogViewModel model)
    {
        var log = await MyWorkouts.FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return ServiceResult.Forbidden();

        var offered = await PlanLinks.WorkoutItemsAsync(
            context, scope.UserId!, DateOnly.FromDateTime(DateTime.Today), log.WorkoutPlanItemId);
        if (CheckWorkoutPlanItem(offered, model.WorkoutPlanItemId) is { } error)
            return ServiceResult.Invalid(nameof(model.WorkoutPlanItemId), error);

        ApplyWorkout(log, model);
        return await SaveAsync("The workout could not be saved. Please try again.", concurrencyMeansGone: true);
    }

    public async Task<ServiceResult> DeleteWorkoutAsync(int id)
    {
        var log = await MyWorkouts.FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return ServiceResult.Forbidden();

        context.WorkoutLogs.Remove(log);
        return await SaveAsync("The workout could not be deleted. Please try again.", concurrencyMeansGone: true);
    }

    // Copies form values onto the entity. Notes are encrypted into NotesEnc (null when blank).
    private void ApplyWorkout(WorkoutLog log, WorkoutLogViewModel model)
    {
        log.LogDate = model.LogDate;
        log.ExerciseName = model.ExerciseName.Trim();
        log.DurationMinutes = model.DurationMinutes!.Value;
        log.CaloriesBurned = model.CaloriesBurned!.Value;
        log.WorkoutPlanItemId = model.WorkoutPlanItemId;
        log.NotesEnc = string.IsNullOrWhiteSpace(model.Notes) ? null : encryption.Encrypt(model.Notes.Trim());
    }

    // ---- Meal logs ----

    public Task<PagedResult<MealLog>> ListMealsAsync(DateOnly? from, DateOnly? to, int page)
    {
        var query = MyMeals.AsNoTracking();
        if (from is not null) query = query.Where(l => l.LogDate >= from.Value);
        if (to is not null) query = query.Where(l => l.LogDate <= to.Value);
        return LogPaging.PageAsync(query.OrderByDescending(l => l.LogDate).ThenByDescending(l => l.Id), page, from, to);
    }

    // Diet plan items for the link dropdown (REQ-FUNC-5.9). When editing, the log's current link stays listed.
    public async Task<List<SelectListItem>> GetMealPlanItemsAsync(int? logId = null)
    {
        int? keepId = null;
        if (logId is not null)
            keepId = await MyMeals.AsNoTracking().Where(l => l.Id == logId).Select(l => l.DietPlanItemId).FirstOrDefaultAsync();
        return await PlanLinks.MealItemsAsync(context, scope.UserId!, DateOnly.FromDateTime(DateTime.Today), keepId);
    }

    public string? CheckMealPlanItem(List<SelectListItem> offered, int? chosenId) =>
        PlanLinks.IsOffered(offered, chosenId) ? null : MealPlanItemError;

    public async Task<MealLogViewModel?> GetMealForEditAsync(int id)
    {
        var log = await MyMeals.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return null;

        return new MealLogViewModel
        {
            Id = log.Id,
            LogDate = log.LogDate,
            MealType = log.MealType,
            Description = log.Description,
            Calories = log.Calories,
            DietPlanItemId = log.DietPlanItemId
        };
    }

    public async Task<ServiceResult> CreateMealAsync(MealLogViewModel model)
    {
        var offered = await GetMealPlanItemsAsync();
        if (CheckMealPlanItem(offered, model.DietPlanItemId) is { } error)
            return ServiceResult.Invalid(nameof(model.DietPlanItemId), error);

        var log = new MealLog { ClientId = scope.UserId! };
        ApplyMeal(log, model);
        context.MealLogs.Add(log);
        return await SaveAsync("The meal could not be saved. Please try again.", concurrencyMeansGone: false);
    }

    public async Task<ServiceResult> UpdateMealAsync(int id, MealLogViewModel model)
    {
        var log = await MyMeals.FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return ServiceResult.Forbidden();

        var offered = await PlanLinks.MealItemsAsync(
            context, scope.UserId!, DateOnly.FromDateTime(DateTime.Today), log.DietPlanItemId);
        if (CheckMealPlanItem(offered, model.DietPlanItemId) is { } error)
            return ServiceResult.Invalid(nameof(model.DietPlanItemId), error);

        ApplyMeal(log, model);
        return await SaveAsync("The meal could not be saved. Please try again.", concurrencyMeansGone: true);
    }

    public async Task<ServiceResult> DeleteMealAsync(int id)
    {
        var log = await MyMeals.FirstOrDefaultAsync(l => l.Id == id);
        if (log is null) return ServiceResult.Forbidden();

        context.MealLogs.Remove(log);
        return await SaveAsync("The meal could not be deleted. Please try again.", concurrencyMeansGone: true);
    }

    // Copies form values onto the entity.
    private static void ApplyMeal(MealLog log, MealLogViewModel model)
    {
        log.LogDate = model.LogDate!.Value;
        log.MealType = model.MealType;
        log.Description = model.Description.Trim();
        log.Calories = model.Calories!.Value;
        log.DietPlanItemId = model.DietPlanItemId;
    }

    // ---- Measurements ----

    // My measurements in the date range, newest first, 10 per page, with blood pressure and heart rate decrypted.
    public async Task<PagedResult<MeasurementRow>> ListMeasurementsAsync(DateOnly? from, DateOnly? to, int page)
    {
        var query = MyMeasurements.AsNoTracking();
        if (from is not null) query = query.Where(m => m.MeasuredOn >= from.Value);
        if (to is not null) query = query.Where(m => m.MeasuredOn <= to.Value);

        var paged = await LogPaging.PageAsync(
            query.OrderByDescending(m => m.MeasuredOn).ThenByDescending(m => m.Id), page, from, to);

        var rows = paged.Items.Select(m => new MeasurementRow(
            m.Id, m.MeasuredOn, m.WeightKg, m.HeightCm, m.Bmi,
            encryption.Decrypt(m.BloodPressureEnc) ?? "",
            encryption.Decrypt(m.HeartRateEnc) ?? "")).ToList();
        return new PagedResult<MeasurementRow>(rows, paged.Page, paged.Pages, paged.From, paged.To);
    }

    // An empty form with the height pre-filled from the last reading.
    public async Task<MeasurementViewModel> NewMeasurementAsync()
    {
        var last = await MyMeasurements.AsNoTracking()
            .OrderByDescending(m => m.MeasuredOn).ThenByDescending(m => m.Id)
            .FirstOrDefaultAsync();
        return new MeasurementViewModel { HeightCm = last?.HeightCm };
    }

    // The measurement as a form model (blood pressure split back into two boxes), or null when it is not mine.
    public async Task<MeasurementViewModel?> GetMeasurementForEditAsync(int id)
    {
        var m = await MyMeasurements.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (m is null) return null;

        var model = new MeasurementViewModel
        {
            Id = m.Id,
            MeasuredOn = m.MeasuredOn,
            WeightKg = m.WeightKg,
            HeightCm = m.HeightCm
        };

        // Blood pressure is stored as "120/80".
        var bp = (encryption.Decrypt(m.BloodPressureEnc) ?? "").Split('/');
        if (bp.Length == 2 && int.TryParse(bp[0], out var systolic) && int.TryParse(bp[1], out var diastolic))
        {
            model.Systolic = systolic;
            model.Diastolic = diastolic;
        }

        if (int.TryParse(encryption.Decrypt(m.HeartRateEnc), out var heartRate))
            model.RestingHeartRate = heartRate;

        return model;
    }

    public async Task<ServiceResult> CreateMeasurementAsync(MeasurementViewModel model)
    {
        var m = new HealthMeasurement { ClientId = scope.UserId! };
        ApplyMeasurement(m, model);
        context.HealthMeasurements.Add(m);
        return await SaveAsync("The measurement could not be saved. Please try again.", concurrencyMeansGone: false);
    }

    public async Task<ServiceResult> UpdateMeasurementAsync(int id, MeasurementViewModel model)
    {
        var m = await MyMeasurements.FirstOrDefaultAsync(x => x.Id == id);
        if (m is null) return ServiceResult.Forbidden();

        ApplyMeasurement(m, model);
        return await SaveAsync("The measurement could not be saved. Please try again.", concurrencyMeansGone: true);
    }

    public async Task<ServiceResult> DeleteMeasurementAsync(int id)
    {
        var m = await MyMeasurements.FirstOrDefaultAsync(x => x.Id == id);
        if (m is null) return ServiceResult.Forbidden();

        context.HealthMeasurements.Remove(m);
        return await SaveAsync("The measurement could not be deleted. Please try again.", concurrencyMeansGone: true);
    }

    // Copies the form values onto the entity. Blood pressure and heart rate are encrypted (null when blank).
    private void ApplyMeasurement(HealthMeasurement m, MeasurementViewModel model)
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

    // ---- Shared ----

    // Saves the staged change. A concurrent change (row already gone) is treated like not-found when
    // updating or deleting; any other database refusal returns the friendly message and keeps nothing.
    private async Task<ServiceResult> SaveAsync(string failMessage, bool concurrencyMeansGone)
    {
        try
        {
            await context.SaveChangesAsync();
            return ServiceResult.Ok();
        }
        catch (DbUpdateConcurrencyException)
        {
            context.ChangeTracker.Clear();
            return concurrencyMeansGone ? ServiceResult.Forbidden() : ServiceResult.Failed(failMessage);
        }
        catch (DbUpdateException)
        {
            context.ChangeTracker.Clear();
            return ServiceResult.Failed(failMessage);
        }
    }
}
