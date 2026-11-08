using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace HealthTrack.ViewModels;

// Form model for adding and editing a workout log (REQ-FUNC-5.5).
public class WorkoutLogViewModel
{
    [BindNever] public int Id { get; set; }   // comes from the route, never from the form

    // Date cannot be in the future. Defaults to today.
    [Required(ErrorMessage = "Please choose the workout date.")]
    [DataType(DataType.Date)]
    [NotInFuture(ErrorMessage = "The workout date cannot be in the future.")]
    [Display(Name = "Date")]
    public DateOnly LogDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);

    [Required(ErrorMessage = "Please enter the exercise name.")]
    [StringLength(100)]
    [Display(Name = "Exercise")]
    public string ExerciseName { get; set; } = string.Empty;

    // Duration must be 1 to 600 minutes, so 0 is rejected.
    [Required(ErrorMessage = "Please enter the duration.")]
    [Range(1, 600, ErrorMessage = "Duration must be between 1 and 600 minutes.")]
    [Display(Name = "Duration (minutes)")]
    public int? DurationMinutes { get; set; }

    // Calories burned must be 0 to 5000.
    [Required(ErrorMessage = "Please enter the calories burned.")]
    [Range(0, 5000, ErrorMessage = "Calories burned must be between 0 and 5000.")]
    [Display(Name = "Calories burned")]
    public int? CaloriesBurned { get; set; }

    // Optional link to today's plan item, used for adherence (REQ-FUNC-5.9).
    [Display(Name = "Plan item (optional)")]
    public int? WorkoutPlanItemId { get; set; }

    [Display(Name = "Notes (optional)")]
    [StringLength(1000)]
    public string? Notes { get; set; }
}