using System.ComponentModel.DataAnnotations;
using HealthTrack.Models;

namespace HealthTrack.ViewModels;

/// <summary>One page of a read-only list: the rows, the clamped page number and the page count (10 rows per page).</summary>
public sealed record LogPage<T>(IReadOnlyList<T> Items, int Page, int Pages);

/// <summary>A workout log as the Trainer sees it. Notes are decrypted by the service ("Unavailable" if they cannot be read).</summary>
public sealed record TrainerWorkoutRow(DateOnly Date, string Exercise, int Minutes, int Calories, string Notes);

/// <summary>A meal log as the Trainer sees it (a meal log stores type, description and calories only).</summary>
public sealed record TrainerMealRow(DateOnly Date, MealType MealType, string Description, int Calories);

/// <summary>A measurement with its calculated BMI (BR-06). Blood pressure and heart rate are decrypted by the service.</summary>
public sealed record TrainerMeasurementRow(DateOnly Date, decimal WeightKg, decimal HeightCm, decimal Bmi, string BloodPressure, string HeartRate);

/// <summary>One feedback this Trainer sent to the Client. Message is null when it cannot be decrypted.</summary>
public sealed record FeedbackHistoryRow(DateTime CreatedAt, string? Message);

/// <summary>
/// Everything the Trainer's read-only client detail page shows (REQ-FUNC-3.3). Draft and FeedbackError carry a rejected
/// feedback form back to the page after the redirect.
/// </summary>
public sealed record TrainerClientDetailViewModel(
    string ClientId,
    string Name,
    bool IsActive,
    decimal? WeightKg,
    DateOnly? MeasuredOn,
    decimal? Bmi,
    string? BmiCategory,
    int? Adherence,
    string AdherenceDisplay,
    bool CanPlan,
    LogPage<TrainerWorkoutRow> Workouts,
    LogPage<TrainerMealRow> Meals,
    LogPage<TrainerMeasurementRow> Measurements,
    IReadOnlyList<FeedbackHistoryRow> Feedback)
{
    public string? Draft { get; init; }
    public string? FeedbackError { get; init; }
}

/// <summary>The "Send feedback" form (REQ-FUNC-3.4): only the message. The Client comes from the route, the Trainer from the sign-in.</summary>
public sealed class SendFeedbackViewModel
{
    // No length attribute on purpose: FeedbackService trims first and then enforces the 1000-character limit, so it is the single
    // validation authority. The textarea carries maxlength="1000" as a convenience.
    [Required(ErrorMessage = "Please write a message.")]
    [Display(Name = "Message")]
    public string Message { get; set; } = string.Empty;
}
