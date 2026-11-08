using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

// Workout and diet plan rules (Component 5): who may see or write a plan (BR-02, BR-03),
// saving plan + items + client alert + audit row in ONE transaction (REQ-NF-RELY-5.4),
// and friendly failures instead of crashes (REQ-NF-RELY-5.5).
public class PlanService(
    ApplicationDbContext context,
    IAccessScopeService scope,
    IAuditService audit,
    NotificationService notifications)
{
    private const string SaveFailed = "The plan could not be saved. Please try again.";
    private const string ArchiveFailed = "The plan could not be archived. Please try again.";

    // Today's plan for the dashboard (REQ-FUNC-2.3, Appendix C.3): workout items of ACTIVE plans covering today whose weekday is
    // today, and every meal item of ACTIVE diet plans covering today (same rules as PlanLinks). An item is done/logged when a
    // log of this client linked to it is dated today; the flag is a correlated EXISTS, so there is no query per item.
    public async Task<TodaysPlan> GetTodaysPlanAsync(string clientId, DateOnly today)
    {
        var day = today.DayOfWeek;

        var workoutTitle = await context.WorkoutPlans.AsNoTracking()
            .Where(p => p.ClientId == clientId && p.IsActive && p.StartDate <= today && p.EndDate >= today)
            .OrderByDescending(p => p.StartDate).ThenByDescending(p => p.Id)
            .Select(p => p.Title).FirstOrDefaultAsync();

        var workout = await context.WorkoutPlanItems.AsNoTracking()
            .Where(i => i.WorkoutPlan.ClientId == clientId && i.WorkoutPlan.IsActive
                && i.WorkoutPlan.StartDate <= today && i.WorkoutPlan.EndDate >= today && i.DayOfWeek == day)
            .OrderBy(i => i.ExerciseName).ThenBy(i => i.Id)
            .Select(i => new
            {
                i.Id, i.ExerciseName, i.Sets, i.Reps, i.DurationMinutes,
                Done = context.WorkoutLogs.Any(l => l.ClientId == clientId && l.WorkoutPlanItemId == i.Id && l.LogDate == today)
            })
            .ToListAsync();

        var dietTitle = await context.DietPlans.AsNoTracking()
            .Where(p => p.ClientId == clientId && p.IsActive && p.StartDate <= today && p.EndDate >= today)
            .OrderByDescending(p => p.StartDate).ThenByDescending(p => p.Id)
            .Select(p => p.Title).FirstOrDefaultAsync();

        var meals = await context.DietPlanItems.AsNoTracking()
            .Where(i => i.DietPlan.ClientId == clientId && i.DietPlan.IsActive
                && i.DietPlan.StartDate <= today && i.DietPlan.EndDate >= today)
            .OrderBy(i => i.MealType).ThenBy(i => i.Id)
            .Select(i => new
            {
                i.Id, i.MealType, i.Description, i.Calories,
                Logged = context.MealLogs.Any(l => l.ClientId == clientId && l.DietPlanItemId == i.Id && l.LogDate == today)
            })
            .ToListAsync();

        return new TodaysPlan(
            workoutTitle, workoutTitle is not null,
            workout.Select(w => new WorkoutItem(w.Id, w.ExerciseName, WorkoutDetail(w.Sets, w.Reps, w.DurationMinutes), w.Done)).ToList(),
            dietTitle, dietTitle is not null,
            meals.Select(m => new MealItem(m.Id, m.MealType, m.Description, m.Calories, m.Logged)).ToList());
    }

    // Short text such as "3 × 10 · 20 min" built from the plan item's optional sets, reps and duration.
    private static string WorkoutDetail(int? sets, int? reps, int? minutes)
    {
        var parts = new List<string>();
        if (sets is not null && reps is not null) parts.Add($"{sets} × {reps}");
        else if (sets is not null) parts.Add($"{sets} sets");
        else if (reps is not null) parts.Add($"{reps} reps");
        if (minutes is not null) parts.Add($"{minutes} min");
        return string.Join(" · ", parts);
    }

    // ---- Reading ----

    // Plans this user may see: a client sees own plans, a trainer sees plans of assigned clients. Active first.
    public Task<List<WorkoutPlan>> ListWorkoutPlansAsync() =>
        scope.ScopeToCurrentUser(context.WorkoutPlans.AsNoTracking(), p => p.ClientId)
            .Include(p => p.Client).Include(p => p.Trainer).Include(p => p.Items)
            .OrderByDescending(p => p.IsActive).ThenByDescending(p => p.StartDate)
            .ToListAsync();

    public Task<List<DietPlan>> ListDietPlansAsync() =>
        scope.ScopeToCurrentUser(context.DietPlans.AsNoTracking(), p => p.ClientId)
            .Include(p => p.Client).Include(p => p.Trainer).Include(p => p.Items)
            .OrderByDescending(p => p.IsActive).ThenByDescending(p => p.StartDate)
            .ToListAsync();

    // One plan, or null when it is missing or not allowed (the two look the same, so ids cannot be guessed).
    public Task<WorkoutPlan?> GetWorkoutPlanAsync(int id) =>
        scope.ScopeToCurrentUser(context.WorkoutPlans.AsNoTracking(), p => p.ClientId)
            .Include(p => p.Client).Include(p => p.Trainer).Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id);

    public Task<DietPlan?> GetDietPlanAsync(int id) =>
        scope.ScopeToCurrentUser(context.DietPlans.AsNoTracking(), p => p.ClientId)
            .Include(p => p.Client).Include(p => p.Trainer).Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id);

    // The trainer's active, assigned clients for the form drop-down.
    public async Task<List<SelectListItem>> GetClientOptionsAsync()
    {
        var me = scope.UserId;
        return await context.Users.AsNoTracking().Where(u => u.TrainerId == me && u.IsActive)
            .OrderBy(u => u.FullName).Select(u => new SelectListItem(u.FullName, u.Id)).ToListAsync();
    }

    // BR-03: true only when the client is assigned to this trainer and the account is active.
    public async Task<bool> CanPlanForAsync(string clientId) =>
        await scope.CanAccessClientAsync(clientId)
        && await context.Users.AnyAsync(u => u.Id == clientId && u.IsActive);

    // The client of an ACTIVE plan this trainer wrote and may still access, or null.
    // Missing, not-yours and archived all look the same (archived plans are read-only, REQ-FUNC-5.3).
    public async Task<string?> FindEditableWorkoutClientIdAsync(int id)
    {
        var me = scope.UserId;
        var clientId = await context.WorkoutPlans.AsNoTracking()
            .Where(p => p.Id == id && p.TrainerId == me && p.IsActive).Select(p => p.ClientId).FirstOrDefaultAsync();
        return clientId is not null && await scope.CanAccessClientAsync(clientId) ? clientId : null;
    }

    public async Task<string?> FindEditableDietClientIdAsync(int id)
    {
        var me = scope.UserId;
        var clientId = await context.DietPlans.AsNoTracking()
            .Where(p => p.Id == id && p.TrainerId == me && p.IsActive).Select(p => p.ClientId).FirstOrDefaultAsync();
        return clientId is not null && await scope.CanAccessClientAsync(clientId) ? clientId : null;
    }

    // The saved plan as a form model for editing, or null when the trainer may not edit it.
    public async Task<WorkoutPlanViewModel?> GetWorkoutPlanForEditAsync(int id)
    {
        var me = scope.UserId;
        var plan = await context.WorkoutPlans.AsNoTracking().Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me && p.IsActive);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId)) return null;

        return new WorkoutPlanViewModel
        {
            Id = plan.Id,
            ClientId = plan.ClientId,
            Title = plan.Title,
            Goal = plan.Goal,
            StartDate = plan.StartDate,
            EndDate = plan.EndDate,
            Items = plan.Items.OrderBy(i => i.DayOfWeek).Select(i => new WorkoutPlanItemViewModel
            {
                Id = i.Id, DayOfWeek = i.DayOfWeek, ExerciseName = i.ExerciseName, Sets = i.Sets, Reps = i.Reps,
                DurationMinutes = i.DurationMinutes, Notes = i.Notes
            }).ToList()
        };
    }

    public async Task<DietPlanViewModel?> GetDietPlanForEditAsync(int id)
    {
        var me = scope.UserId;
        var plan = await context.DietPlans.AsNoTracking().Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me && p.IsActive);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId)) return null;

        return new DietPlanViewModel
        {
            Id = plan.Id,
            ClientId = plan.ClientId,
            Title = plan.Title,
            DailyCalorieTarget = plan.DailyCalorieTarget,
            StartDate = plan.StartDate,
            EndDate = plan.EndDate,
            Items = plan.Items.OrderBy(i => i.MealType).Select(i => new DietPlanItemViewModel
            {
                Id = i.Id, MealType = i.MealType, Description = i.Description, Calories = i.Calories,
                ProteinG = i.ProteinG, CarbsG = i.CarbsG, FatG = i.FatG
            }).ToList()
        };
    }

    // ---- Writing ----

    // Create a workout plan for an assigned client. The trainer id comes from the login, never from the form.
    public async Task<ServiceResult> CreateWorkoutPlanAsync(WorkoutPlanViewModel vm)
    {
        if (!await CanPlanForAsync(vm.ClientId)) return ServiceResult.Forbidden();

        var plan = new WorkoutPlan { TrainerId = scope.UserId!, ClientId = vm.ClientId };
        ApplyWorkout(plan, vm);
        context.WorkoutPlans.Add(plan);
        return await SaveWithAlertAsync(plan.ClientId, "WorkoutPlan", () => plan.Id,
            $"A new workout plan was assigned to you: {plan.Title}.", "WorkoutPlanCreated");
    }

    // Save changes to a workout plan: the old exercise rows are replaced by the new ones.
    public async Task<ServiceResult> EditWorkoutPlanAsync(int id, WorkoutPlanViewModel vm)
    {
        var me = scope.UserId;
        var plan = await context.WorkoutPlans.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me && p.IsActive);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId)) return ServiceResult.Forbidden();

        ApplyWorkoutHeader(plan, vm);
        SyncItems(plan.Items, vm.Items, i => i.Id, r => r.Id, context.WorkoutPlanItems.RemoveRange, ApplyWorkoutItem);
        return await SaveWithAlertAsync(plan.ClientId, "WorkoutPlan", () => plan.Id,
            $"Your workout plan was updated: {plan.Title}.", "WorkoutPlanEdited");
    }

    public async Task<ServiceResult> CreateDietPlanAsync(DietPlanViewModel vm)
    {
        if (!await CanPlanForAsync(vm.ClientId)) return ServiceResult.Forbidden();

        var plan = new DietPlan { TrainerId = scope.UserId!, ClientId = vm.ClientId };
        ApplyDiet(plan, vm);
        context.DietPlans.Add(plan);
        return await SaveWithAlertAsync(plan.ClientId, "DietPlan", () => plan.Id,
            $"A new diet plan was assigned to you: {plan.Title}.", "DietPlanCreated");
    }

    public async Task<ServiceResult> EditDietPlanAsync(int id, DietPlanViewModel vm)
    {
        var me = scope.UserId;
        var plan = await context.DietPlans.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me && p.IsActive);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId)) return ServiceResult.Forbidden();

        ApplyDietHeader(plan, vm);
        SyncItems(plan.Items, vm.Items, i => i.Id, r => r.Id, context.DietPlanItems.RemoveRange, ApplyDietItem);
        return await SaveWithAlertAsync(plan.ClientId, "DietPlan", () => plan.Id,
            $"Your diet plan was updated: {plan.Title}.", "DietPlanEdited");
    }

    // Archive = hide the plan from the active list but keep it in history. A plan changed or removed
    // by someone else in the meantime is treated like a missing one.
    public async Task<ServiceResult> ArchiveWorkoutPlanAsync(int id)
    {
        var me = scope.UserId;
        var plan = await context.WorkoutPlans.FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId)) return ServiceResult.Forbidden();
        if (!plan.IsActive) return ServiceResult.Ok(plan.Id);   // already archived: harmless no-op, no second audit row

        plan.IsActive = false;
        return await SaveArchiveAsync("WorkoutPlanArchived", plan.Id);
    }

    public async Task<ServiceResult> ArchiveDietPlanAsync(int id)
    {
        var me = scope.UserId;
        var plan = await context.DietPlans.FirstOrDefaultAsync(p => p.Id == id && p.TrainerId == me);
        if (plan is null || !await scope.CanAccessClientAsync(plan.ClientId)) return ServiceResult.Forbidden();
        if (!plan.IsActive) return ServiceResult.Ok(plan.Id);   // already archived: harmless no-op, no second audit row

        plan.IsActive = false;
        return await SaveArchiveAsync("DietPlanArchived", plan.Id);
    }

    // ---- Helpers ----

    // Copy the form values into a new workout plan (header, then every exercise row).
    private static void ApplyWorkout(WorkoutPlan plan, WorkoutPlanViewModel vm)
    {
        ApplyWorkoutHeader(plan, vm);
        foreach (var row in vm.Items)
        {
            var item = new WorkoutPlanItem();
            ApplyWorkoutItem(item, row);
            plan.Items.Add(item);
        }
    }

    private static void ApplyWorkoutHeader(WorkoutPlan plan, WorkoutPlanViewModel vm)
    {
        plan.Title = vm.Title.Trim();
        plan.Goal = string.IsNullOrWhiteSpace(vm.Goal) ? null : vm.Goal.Trim();
        plan.StartDate = vm.StartDate!.Value;
        plan.EndDate = vm.EndDate!.Value;
    }

    private static void ApplyWorkoutItem(WorkoutPlanItem item, WorkoutPlanItemViewModel row)
    {
        item.DayOfWeek = row.DayOfWeek;
        item.ExerciseName = row.ExerciseName.Trim();
        item.Sets = row.Sets;
        item.Reps = row.Reps;
        item.DurationMinutes = row.DurationMinutes;
        item.Notes = string.IsNullOrWhiteSpace(row.Notes) ? null : row.Notes.Trim();
    }

    // Copy the form values into a new diet plan and add one item per meal row.
    private static void ApplyDiet(DietPlan plan, DietPlanViewModel vm)
    {
        ApplyDietHeader(plan, vm);
        foreach (var row in vm.Items)
        {
            var item = new DietPlanItem();
            ApplyDietItem(item, row);
            plan.Items.Add(item);
        }
    }

    private static void ApplyDietHeader(DietPlan plan, DietPlanViewModel vm)
    {
        plan.Title = vm.Title.Trim();
        plan.DailyCalorieTarget = vm.DailyCalorieTarget!.Value;
        plan.StartDate = vm.StartDate!.Value;
        plan.EndDate = vm.EndDate!.Value;
    }

    private static void ApplyDietItem(DietPlanItem item, DietPlanItemViewModel row)
    {
        item.MealType = row.MealType;
        item.Description = row.Description.Trim();
        item.Calories = row.Calories;
        item.ProteinG = row.ProteinG;
        item.CarbsG = row.CarbsG;
        item.FatG = row.FatG;
    }

    // Updates a plan's items in place so logs keep their link. A posted row whose Id is one of THIS plan's
    // already loaded items updates that item. A row with no Id, an unknown Id (for example another plan's;
    // it is never looked up) or a repeated Id becomes a new item. Loaded items that were not posted are
    // removed (their logs keep existing with a null link).
    private static void SyncItems<TItem, TRow>(
        ICollection<TItem> items, IEnumerable<TRow> rows, Func<TItem, int> itemId, Func<TRow, int?> rowId,
        Action<IEnumerable<TItem>> remove, Action<TItem, TRow> apply)
        where TItem : class, new()
    {
        var byId = items.ToDictionary(itemId);
        var kept = new HashSet<int>();
        var added = new List<TItem>();

        foreach (var row in rows)
        {
            if (rowId(row) is { } id && byId.TryGetValue(id, out var existing) && kept.Add(id))
            {
                apply(existing, row);
            }
            else
            {
                var created = new TItem();
                apply(created, row);
                added.Add(created);
            }
        }

        var removed = byId.Where(p => !kept.Contains(p.Key)).Select(p => p.Value).ToList();
        remove(removed);
        foreach (var item in removed) items.Remove(item);
        foreach (var item in added) items.Add(item);
    }

    // Saves the staged plan, its alert to the client and the audit row in ONE transaction (REQ-NF-RELY-5.4).
    // On any failure nothing is kept (leaving without Commit rolls back) and a friendly message is returned.
    private async Task<ServiceResult> SaveWithAlertAsync(
        string clientId, string relatedType, Func<int> planId, string message, string action)
    {
        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            await context.SaveChangesAsync();

            // AddAsync returns Failed (instead of throwing) when the alert cannot be saved.
            if (await notifications.AddAsync(clientId, NotificationType.Alert, message,
                    relatedType: relatedType, relatedId: planId()) == AddResult.Failed)
            {
                context.ChangeTracker.Clear();
                return ServiceResult.Failed(SaveFailed);
            }

            await audit.LogAsync(scope.UserId, action, $"Plan {planId()}");
            await transaction.CommitAsync();
            return ServiceResult.Ok(planId());
        }
        catch (DbUpdateException)   // includes DbUpdateConcurrencyException
        {
            context.ChangeTracker.Clear();
            return ServiceResult.Failed(SaveFailed);
        }
    }

    // Saves the archive flag and the audit row together. A concurrent change (row already gone) is
    // treated like not-found; any other database refusal returns a friendly message.
    private async Task<ServiceResult> SaveArchiveAsync(string action, int planId)
    {
        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            await context.SaveChangesAsync();
            await audit.LogAsync(scope.UserId, action, $"Plan {planId}");
            await transaction.CommitAsync();
            return ServiceResult.Ok(planId);
        }
        catch (DbUpdateConcurrencyException)
        {
            context.ChangeTracker.Clear();
            return ServiceResult.Forbidden();
        }
        catch (DbUpdateException)
        {
            context.ChangeTracker.Clear();
            return ServiceResult.Failed(ArchiveFailed);
        }
    }
}
