using HealthTrack.Data;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

// Plan items a Client can link a log to (REQ-FUNC-5.9). Only the client's own active plans are offered,
// so ProgressService.GetAdherence counts the log and a client cannot link to someone else's plan.
internal static class PlanLinks
{
    // Workout plan items planned for today. keepId stays in the list so an edited log keeps its link.
    public static async Task<List<SelectListItem>> WorkoutItemsAsync(
        ApplicationDbContext db, string clientId, DateOnly today, int? keepId = null)
    {
        var day = today.DayOfWeek;
        var items = await db.WorkoutPlanItems.AsNoTracking()
            .Where(i => i.WorkoutPlan.ClientId == clientId
                && ((i.WorkoutPlan.IsActive && i.WorkoutPlan.StartDate <= today
                     && i.WorkoutPlan.EndDate >= today && i.DayOfWeek == day)
                    || i.Id == keepId))
            .OrderBy(i => i.ExerciseName)
            .Select(i => new { i.Id, i.ExerciseName, PlanTitle = i.WorkoutPlan.Title })
            .ToListAsync();

        return items.Select(i => new SelectListItem($"{i.ExerciseName} ({i.PlanTitle})", i.Id.ToString())).ToList();
    }

    // Meal items of the client's diet plans that are active today. keepId stays in the list when editing.
    public static async Task<List<SelectListItem>> MealItemsAsync(
        ApplicationDbContext db, string clientId, DateOnly today, int? keepId = null)
    {
        var items = await db.DietPlanItems.AsNoTracking()
            .Where(i => i.DietPlan.ClientId == clientId
                && ((i.DietPlan.IsActive && i.DietPlan.StartDate <= today && i.DietPlan.EndDate >= today)
                    || i.Id == keepId))
            .OrderBy(i => i.MealType).ThenBy(i => i.Description)
            .Select(i => new { i.Id, i.MealType, i.Description })
            .ToListAsync();

        return items.Select(i => new SelectListItem($"{i.MealType}: {i.Description}", i.Id.ToString())).ToList();
    }

    // True when no item is chosen (the link is optional) or the chosen item is one of the offered ones.
    public static bool IsOffered(IEnumerable<SelectListItem> offered, int? chosenId) =>
        chosenId is null || offered.Any(o => o.Value == chosenId.Value.ToString());
}
