using System.ComponentModel.DataAnnotations;
using HealthTrack.Models;

namespace HealthTrack.Tests.Models;

/// <summary>Builders for valid entities and a validation helper shared by the model tests.</summary>
internal static class TestData
{
    public static HealthMeasurement ValidMeasurement() => new()
    {
        ClientId = "client-1",
        MeasuredOn = new DateOnly(2026, 10, 1),
        WeightKg = 70m,
        HeightCm = 175m
    };

    public static WorkoutLog ValidWorkoutLog() => new()
    {
        ClientId = "client-1",
        ExerciseName = "Run",
        LogDate = new DateOnly(2026, 10, 1),
        DurationMinutes = 30,
        CaloriesBurned = 300
    };

    public static MealLog ValidMealLog() => new()
    {
        ClientId = "client-1",
        MealType = MealType.Lunch,
        Description = "Rice and chicken",
        LogDate = new DateOnly(2026, 10, 1),
        Calories = 600
    };

    public static DietPlan ValidDietPlan() => new()
    {
        TrainerId = "trainer-1",
        ClientId = "client-1",
        Title = "Cut",
        DailyCalorieTarget = 2000,
        StartDate = new DateOnly(2026, 10, 1),
        EndDate = new DateOnly(2026, 10, 31)
    };

    public static WorkoutPlan ValidWorkoutPlan() => new()
    {
        TrainerId = "trainer-1",
        ClientId = "client-1",
        Title = "Strength",
        StartDate = new DateOnly(2026, 10, 1),
        EndDate = new DateOnly(2026, 10, 31)
    };

    public static Appointment ValidAppointment() => new()
    {
        ClientId = "client-1",
        ProviderId = "trainer-1",
        StartUtc = new DateTime(2026, 10, 20, 10, 0, 0, DateTimeKind.Utc),
        EndUtc = new DateTime(2026, 10, 20, 11, 0, 0, DateTimeKind.Utc),
        ReasonEnc = "ciphertext"
    };

    public static ApplicationUser ValidUser() => new()
    {
        UserName = "a@b.com",
        Email = "a@b.com",
        FullName = "Ada Lovelace",
        Gender = "Female",
        HeightCm = 170m,
        DateOfBirth = new DateOnly(1990, 1, 1),
        PrivacyConsentAt = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)
    };

    /// <summary>Validates every property (and IValidatableObject) and returns the failures.</summary>
    public static List<ValidationResult> Validate(object instance)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true);
        return results;
    }

    public static bool HasErrorOn(List<ValidationResult> results, string member) =>
        results.Any(r => r.MemberNames.Contains(member));
}
