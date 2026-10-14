using HealthTrack.Models;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Models;

/// <summary>Data-annotation and IValidatableObject rules from Appendix B and BR-07.</summary>
[TestClass]
public sealed class ValidationTests
{
    [TestMethod]
    public void ValidEntities_HaveNoErrors()
    {
        Assert.IsEmpty(Validate(ValidMeasurement()));
        Assert.IsEmpty(Validate(ValidWorkoutLog()));
        Assert.IsEmpty(Validate(ValidMealLog()));
        Assert.IsEmpty(Validate(ValidDietPlan()));
        Assert.IsEmpty(Validate(ValidWorkoutPlan()));
        Assert.IsEmpty(Validate(ValidAppointment()));
        Assert.IsEmpty(Validate(ValidUser()));
    }

    // 1. The key test: an implausible weight is rejected and the error is attached to WeightKg.
    [TestMethod]
    public void HealthMeasurement_Weight900_FailsOnWeightKg()
    {
        var m = ValidMeasurement();
        m.WeightKg = 900m;

        var results = Validate(m);

        Assert.IsTrue(HasErrorOn(results, nameof(HealthMeasurement.WeightKg)), "Expected a validation error on WeightKg.");
    }

    // 2. Boundaries for WeightKg (20 to 500) and HeightCm (50 to 250).
    [TestMethod]
    [DataRow(19.9, false)]
    [DataRow(20.0, true)]
    [DataRow(500.0, true)]
    [DataRow(500.1, false)]
    public void HealthMeasurement_WeightBoundaries(double weight, bool valid)
    {
        var m = ValidMeasurement();
        m.WeightKg = (decimal)weight;

        Assert.AreEqual(valid, !HasErrorOn(Validate(m), nameof(HealthMeasurement.WeightKg)));
    }

    [TestMethod]
    [DataRow(49.9, false)]
    [DataRow(50.0, true)]
    [DataRow(250.0, true)]
    [DataRow(250.1, false)]
    public void HealthMeasurement_HeightBoundaries(double height, bool valid)
    {
        var m = ValidMeasurement();
        m.HeightCm = (decimal)height;

        Assert.AreEqual(valid, !HasErrorOn(Validate(m), nameof(HealthMeasurement.HeightCm)));
    }

    // 3. Other numeric ranges.
    [TestMethod]
    [DataRow(0, false)]
    [DataRow(1, true)]
    [DataRow(600, true)]
    [DataRow(601, false)]
    public void WorkoutLog_DurationMinutesBoundaries(int minutes, bool valid)
    {
        var log = ValidWorkoutLog();
        log.DurationMinutes = minutes;

        Assert.AreEqual(valid, !HasErrorOn(Validate(log), nameof(WorkoutLog.DurationMinutes)));
    }

    [TestMethod]
    [DataRow(-1, false)]
    [DataRow(0, true)]
    [DataRow(5000, true)]
    [DataRow(5001, false)]
    public void WorkoutLog_CaloriesBurnedBoundaries(int calories, bool valid)
    {
        var log = ValidWorkoutLog();
        log.CaloriesBurned = calories;

        Assert.AreEqual(valid, !HasErrorOn(Validate(log), nameof(WorkoutLog.CaloriesBurned)));
    }

    [TestMethod]
    [DataRow(5000, true)]
    [DataRow(5001, false)]
    public void MealLog_CaloriesBoundaries(int calories, bool valid)
    {
        var log = ValidMealLog();
        log.Calories = calories;

        Assert.AreEqual(valid, !HasErrorOn(Validate(log), nameof(MealLog.Calories)));
    }

    [TestMethod]
    [DataRow(499, false)]
    [DataRow(500, true)]
    [DataRow(6000, true)]
    [DataRow(6001, false)]
    public void DietPlan_DailyCalorieTargetBoundaries(int target, bool valid)
    {
        var plan = ValidDietPlan();
        plan.DailyCalorieTarget = target;

        Assert.AreEqual(valid, !HasErrorOn(Validate(plan), nameof(DietPlan.DailyCalorieTarget)));
    }

    [TestMethod]
    public void WorkoutPlanItem_DayOfWeekOutsideZeroToSix_Fails()
    {
        var item = new WorkoutPlanItem { ExerciseName = "Squat", DayOfWeek = (DayOfWeek)7 };

        Assert.IsTrue(HasErrorOn(Validate(item), nameof(WorkoutPlanItem.DayOfWeek)));
    }

    [TestMethod]
    public void WorkoutPlanItem_DayOfWeekInRange_Passes()
    {
        var item = new WorkoutPlanItem { ExerciseName = "Squat", DayOfWeek = DayOfWeek.Saturday };

        Assert.IsFalse(HasErrorOn(Validate(item), nameof(WorkoutPlanItem.DayOfWeek)));
    }

    // 4. Required fields.
    [TestMethod]
    public void ApplicationUser_EmptyFullName_Fails()
    {
        var user = ValidUser();
        user.FullName = string.Empty;

        Assert.IsTrue(HasErrorOn(Validate(user), nameof(ApplicationUser.FullName)));
    }

    [TestMethod]
    public void WorkoutPlan_EmptyTitle_Fails()
    {
        var plan = ValidWorkoutPlan();
        plan.Title = string.Empty;

        Assert.IsTrue(HasErrorOn(Validate(plan), nameof(WorkoutPlan.Title)));
    }

    [TestMethod]
    public void StringLength_LimitsFromAppendixB()
    {
        var user = ValidUser();
        user.FullName = new string('a', 101);
        Assert.IsTrue(HasErrorOn(Validate(user), nameof(ApplicationUser.FullName)));

        var plan = ValidWorkoutPlan();
        plan.Title = new string('a', 101);
        Assert.IsTrue(HasErrorOn(Validate(plan), nameof(WorkoutPlan.Title)));

        var meal = ValidMealLog();
        meal.Description = new string('a', 301);
        Assert.IsTrue(HasErrorOn(Validate(meal), nameof(MealLog.Description)));
    }

    // 5. Date rules (IValidatableObject).
    [TestMethod]
    public void WorkoutPlan_EndDateBeforeStartDate_Fails()
    {
        var plan = ValidWorkoutPlan();
        plan.EndDate = plan.StartDate.AddDays(-1);

        Assert.IsTrue(HasErrorOn(Validate(plan), nameof(WorkoutPlan.EndDate)));
    }

    [TestMethod]
    public void WorkoutPlan_EndDateEqualToStartDate_Passes()
    {
        var plan = ValidWorkoutPlan();
        plan.EndDate = plan.StartDate;

        Assert.IsEmpty(Validate(plan));
    }

    [TestMethod]
    public void DietPlan_EndDateBeforeStartDate_Fails()
    {
        var plan = ValidDietPlan();
        plan.EndDate = plan.StartDate.AddDays(-1);

        Assert.IsTrue(HasErrorOn(Validate(plan), nameof(DietPlan.EndDate)));
    }

    [TestMethod]
    public void Appointment_EndNotAfterStart_Fails()
    {
        var earlier = ValidAppointment();
        earlier.EndUtc = earlier.StartUtc.AddMinutes(-30);
        Assert.IsTrue(HasErrorOn(Validate(earlier), nameof(Appointment.EndUtc)));

        var equal = ValidAppointment();
        equal.EndUtc = equal.StartUtc;
        Assert.IsTrue(HasErrorOn(Validate(equal), nameof(Appointment.EndUtc)));
    }
}
