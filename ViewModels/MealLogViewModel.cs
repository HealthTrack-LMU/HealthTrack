using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using HealthTrack.Models;

namespace HealthTrack.ViewModels;

// Form model for adding and editing a meal log (REQ-FUNC-5.7).
public class MealLogViewModel
{
    [BindNever] public int Id { get; set; }   // comes from the route, never from the form

    // Date cannot be in the future. Defaults to today.
    [Required(ErrorMessage = "Please choose the meal date.")]
    [DataType(DataType.Date)]
    [NotInFuture(ErrorMessage = "The meal date cannot be in the future.")]
    [Display(Name = "Date")]
    public DateOnly? LogDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);

    // Rejects numbers that are not a meal type (for example 99).
    [EnumDataType(typeof(MealType), ErrorMessage = "Choose a valid meal type.")]
    [Display(Name = "Meal type")]
    public MealType MealType { get; set; }

    [Required(ErrorMessage = "Description is required.")]
    [StringLength(300, ErrorMessage = "Description can be at most 300 characters.")]
    public string Description { get; set; } = string.Empty;

    // Calories must be 0 to 5000.
    [Required(ErrorMessage = "Enter the calories.")]
    [Range(0, 5000, ErrorMessage = "Calories must be between 0 and 5000.")]
    public int? Calories { get; set; }

    // Optional link to an item of the active diet plan, used for adherence (REQ-FUNC-5.9).
    [Display(Name = "Plan item (optional)")]
    public int? DietPlanItemId { get; set; }
}