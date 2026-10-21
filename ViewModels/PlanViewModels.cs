using System.ComponentModel.DataAnnotations;
using HealthTrack.Models;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace HealthTrack.ViewModels;

// One exercise row inside the workout plan form.
public class WorkoutPlanItemViewModel
{
    public DayOfWeek DayOfWeek { get; set; } = DayOfWeek.Monday;

    [Required(ErrorMessage = "Exercise name is required."), StringLength(100)]
    public string ExerciseName { get; set; } = string.Empty;

    // Optional numbers, each with a sensible range.
    [Range(1, 100, ErrorMessage = "Sets must be 1 to 100.")] public int? Sets { get; set; }
    [Range(1, 1000, ErrorMessage = "Reps must be 1 to 1000.")] public int? Reps { get; set; }
    [Range(1, 600, ErrorMessage = "Duration must be 1 to 600 minutes.")] public int? DurationMinutes { get; set; }
    [StringLength(500)] public string? Notes { get; set; }
}

// The whole workout plan form: a header plus a list of exercise rows.
// The view model is used instead of the database model, so the form only sends the fields we allow.
public class WorkoutPlanViewModel : IValidatableObject
{
    public int? Id { get; set; }   // empty when creating, set when editing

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