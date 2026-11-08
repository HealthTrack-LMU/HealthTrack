using HealthTrack.Models;

namespace HealthTrack.ViewModels;

/// <summary>
/// What the Client dashboard shows (REQ-FUNC-2.2 to 2.6): typed values only, with null meaning "no data".
/// Times are UTC; the view converts them to local time. Only the signed-in Client's own data (BR-02).
/// </summary>
public sealed record ClientDashboardViewModel(
    DateOnly Today,
    decimal? WeightKg,
    DateOnly? MeasuredOn,
    decimal? Bmi,
    string? BmiCategory,
    decimal? WeightChange30Days,
    int CaloriesBurned7Days,
    int CaloriesToday,
    int? CalorieTarget,
    TodaysPlan Plan,
    IReadOnlyList<UpcomingAppointment> Appointments,
    int UnreadCount,
    IReadOnlyList<NotificationRow> Notices,
    ClientFeedback Feedback);

/// <summary>Today's plan items with their done flags. HasWorkoutPlan is false when no active plan covers today (a plan with no item today is a rest day).</summary>
public sealed record TodaysPlan(
    string? WorkoutTitle,
    bool HasWorkoutPlan,
    IReadOnlyList<WorkoutItem> Workout,
    string? DietTitle,
    bool HasDietPlan,
    IReadOnlyList<MealItem> Meals);

/// <summary>One workout plan item planned for today; Done when a log linked to it is dated today (Appendix C.3).</summary>
public sealed record WorkoutItem(int Id, string Exercise, string Detail, bool Done);

/// <summary>One diet plan item of an active plan; Logged when a log linked to it is dated today.</summary>
public sealed record MealItem(int Id, MealType MealType, string Description, int Calories, bool Logged);

/// <summary>One upcoming appointment (REQ-FUNC-2.4): no reason, which the dashboard never reads.</summary>
public sealed record UpcomingAppointment(DateTime StartUtc, DateTime EndUtc, string Provider, AppointmentStatus Status);

/// <summary>Whether the latest trainer feedback exists, is shown, or could not be decrypted.</summary>
public enum FeedbackStatus { None, Available, Unreadable }

/// <summary>The newest trainer feedback for a Client (REQ-FUNC-2.5). Message is null unless Available.</summary>
public sealed record ClientFeedback(FeedbackStatus Status, string? Message, string? TrainerName, DateTime? CreatedAt)
{
    public static ClientFeedback None { get; } = new(FeedbackStatus.None, null, null, null);
}
