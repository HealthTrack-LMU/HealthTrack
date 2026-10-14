namespace HealthTrack.Models;

/// <summary>Kind of meal in a diet plan item or meal log. Stored as tinyint.</summary>
public enum MealType : byte
{
    Breakfast = 0,
    Lunch = 1,
    Dinner = 2,
    Snack = 3
}
