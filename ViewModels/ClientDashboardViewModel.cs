namespace HealthTrack.ViewModels;

/// <summary>What the Client dashboard shows (REQ-FUNC-2.2 to 2.6). Only the signed-in Client's own data (BR-02).</summary>
public sealed record ClientDashboardViewModel(
    decimal WeightKg,
    decimal Bmi,
    string BmiCategory,
    int CaloriesBurned7Days,
    int CaloriesToday,
    int CalorieTarget,
    string WorkoutTitle,
    IReadOnlyList<WorkoutItem> Workout,
    IReadOnlyList<MealItem> Meals,
    IReadOnlyList<UpcomingAppointment> Appointments,
    int UnreadCount,
    IReadOnlyList<NoticeItem> Notices,
    TrainerFeedback? Feedback,
    IReadOnlyList<double> Weights30Days);

public sealed record WorkoutItem(string Exercise, string Detail, bool Done);

public sealed record MealItem(string Meal, string Food, int Kcal, bool Logged);

public sealed record UpcomingAppointment(string Day, string Month, string Time, string Title, string Provider, string Status);

public sealed record NoticeItem(string Text, string Time, string Tone);

public sealed record TrainerFeedback(string Message, string Trainer, string When);
