using System.ComponentModel.DataAnnotations;
using HealthTrack.Models;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace HealthTrack.ViewModels;

// One exercise row inside the workout plan form.
public class WorkoutPlanItemViewModel : IValidatableObject
{
    // Id of the saved item when editing; empty for a new row. PlanService matches it against this plan's own items only.
    public int? Id { get; set; }

    // Rejects numbers that are not a day (for example 99).
    [EnumDataType(typeof(DayOfWeek), ErrorMessage = "Choose a valid day.")]
    public DayOfWeek DayOfWeek { get; set; } = DayOfWeek.Monday;

    [Required(ErrorMessage = "Exercise name is required."), StringLength(100)]
    public string ExerciseName { get; set; } = string.Empty;

    // Optional numbers, each with a sensible range.
    [Range(1, 100, ErrorMessage = "Sets must be 1 to 100.")] public int? Sets { get; set; }
    [Range(1, 1000, ErrorMessage = "Reps must be 1 to 1000.")] public int? Reps { get; set; }
    [Range(1, 600, ErrorMessage = "Duration must be 1 to 600 minutes.")] public int? DurationMinutes { get; set; }
    [StringLength(500)] public string? Notes { get; set; }

    // An exercise needs reps or a duration (Sets stays optional).
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Reps is null && DurationMinutes is null)
        {
            yield return new ValidationResult("Enter reps or a duration for this exercise.");
        }
    }
}

// The whole workout plan form: a header plus a list of exercise rows.
// The view model is used instead of the database model, so the form only sends the fields we allow.
public class WorkoutPlanViewModel : IValidatableObject
{
    [BindNever] public int? Id { get; set; }   // empty when creating; comes from the route when editing, never from the form

    [Required(ErrorMessage = "Choose a client.")] public string ClientId { get; set; } = string.Empty;
    [Required, StringLength(100)] public string Title { get; set; } = string.Empty;   // max 100 characters
    [StringLength(200)] public string? Goal { get; set; }
    [Required, DataType(DataType.Date), Display(Name = "Start date")] public DateOnly? StartDate { get; set; }
    [Required, DataType(DataType.Date), Display(Name = "End date")] public DateOnly? EndDate { get; set; }
    public List<WorkoutPlanItemViewModel> Items { get; set; } = [];

    // The trainer's assigned clients for the drop-down. The controller fills it.
    public IEnumerable<SelectListItem> Clients { get; set; } = [];

    // Extra rules that one attribute cannot check.
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // End date must not be before start date.
        if (StartDate.HasValue && EndDate.HasValue && EndDate < StartDate)
        {
            yield return new ValidationResult("End date must not be before the start date.", [nameof(EndDate)]);
        }

        // A plan needs at least one exercise.
        if (Items.Count == 0)
        {
            yield return new ValidationResult("Add at least one exercise to the plan.", [nameof(Items)]);
        }
    }
}

// One meal row inside a diet plan (breakfast, lunch, ...).
public class DietPlanItemViewModel
{
    // Id of the saved item when editing; empty for a new row. PlanService matches it against this plan's own items only.
    public int? Id { get; set; }

    // Rejects numbers that are not a meal type (for example 99).
    [EnumDataType(typeof(MealType), ErrorMessage = "Choose a valid meal type.")]
    public MealType MealType { get; set; }

    [Required(ErrorMessage = "Description is required."), StringLength(300)]
    public string Description { get; set; } = string.Empty;

    // Calories can be 0 to 5000 for a single meal.
    [Range(0, 5000, ErrorMessage = "Calories must be 0 to 5000.")] public int Calories { get; set; }

    // Macros are optional.
    [Range(0, 1000)] public decimal? ProteinG { get; set; }
    [Range(0, 1000)] public decimal? CarbsG { get; set; }
    [Range(0, 1000)] public decimal? FatG { get; set; }
}

// The whole diet plan form: plan details plus a list of meals.
public class DietPlanViewModel : IValidatableObject
{
    [BindNever] public int? Id { get; set; }

    [Required(ErrorMessage = "Choose a client.")] public string ClientId { get; set; } = string.Empty;
    [Required, StringLength(100)] public string Title { get; set; } = string.Empty;

    [Required(ErrorMessage = "Enter a daily calorie target."), Range(500, 6000, ErrorMessage = "Daily calorie target must be 500 to 6000.")]
    [Display(Name = "Daily calorie target")]
    public int? DailyCalorieTarget { get; set; }

    [Required, DataType(DataType.Date), Display(Name = "Start date")] public DateOnly? StartDate { get; set; }
    [Required, DataType(DataType.Date), Display(Name = "End date")] public DateOnly? EndDate { get; set; }
    public List<DietPlanItemViewModel> Items { get; set; } = [];

    // Filled by the controller, only used to show the client dropdown.
    public IEnumerable<SelectListItem> Clients { get; set; } = [];

    // Extra rules that attributes cannot express.
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // End date must not come before the start date.
        if (StartDate.HasValue && EndDate.HasValue && EndDate < StartDate)
        {
            yield return new ValidationResult("End date must not be before the start date.", [nameof(EndDate)]);
        }

        // A plan with no meals is not useful.
        if (Items.Count == 0)
        {
            yield return new ValidationResult("Add at least one meal to the plan.", [nameof(Items)]);
        }
    }
}