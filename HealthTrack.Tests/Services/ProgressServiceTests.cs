using Microsoft.VisualStudio.TestTools.UnitTesting;
using HealthTrack.Services;
using HealthTrack.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HealthTrack.Tests.Services
{
    [TestClass]
    public class ProgressServiceTests
    {
        private readonly ProgressService _progressService = new ProgressService(null!);

        [TestMethod]
        public void CalculateBmi_ValidWeightAndHeight_ReturnsExpectedBmi()
        {
            // Arrange (Given a Client logs weight 70 kg and height 175 cm)[cite: 22]
            decimal weightKg = 70m;
            decimal heightCm = 175m;

            // Act
            decimal bmi = _progressService.CalculateBmi(weightKg, heightCm);

            // Assert (Then BMI is 22.9)[cite: 22]
            Assert.AreEqual(22.9m, bmi);
        }

        [TestMethod]
        [DataRow(50.0, 170, 17.3, "Underweight")]
        [DataRow(70.0, 175, 22.9, "Normal")]
        [DataRow(80.0, 170, 27.7, "Overweight")]
        [DataRow(95.0, 165, 34.9, "Obese")]
        public void GetBmiCategory_BoundaryValues_ReturnsCorrectCategory(double weight, double height, double expectedBmi, string expectedCategory)
        {
            decimal bmi = _progressService.CalculateBmi((decimal)weight, (decimal)height);
            string category = _progressService.GetBmiCategory(bmi);

            Assert.AreEqual((decimal)expectedBmi, bmi);
            Assert.AreEqual(expectedCategory, category);
        }

        [TestMethod]
        public void GetWeightTrend_90DayRange_ExcludesOlderPoints()
        {
            // Arrange (REQ-FUNC-7.1)[cite: 22]
            string clientId = "client-test-id";
            DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
            
            var measurements = new List<HealthMeasurement>
            {
                new HealthMeasurement { ClientId = clientId, MeasuredOn = today.AddDays(-100), WeightKg = 80m, HeightCm = 175m },
                new HealthMeasurement { ClientId = clientId, MeasuredOn = today.AddDays(-60), WeightKg = 75m, HeightCm = 175m },
                new HealthMeasurement { ClientId = clientId, MeasuredOn = today.AddDays(-5), WeightKg = 72m, HeightCm = 175m }
            };

            // Act
            var trendData = _progressService.FilterWeightTrend(measurements, 90);

            // Assert
            Assert.AreEqual(2, trendData.Count);
            Assert.IsTrue(trendData.All(m => m.MeasuredOn >= today.AddDays(-90)));
        }

        [TestMethod]
        public void GetWeeklyCalories_SameWeekLogs_AggregatesCorrectly()
        {
            // Arrange (REQ-FUNC-7.3)[cite: 22]
            string clientId = "client-test-id";
            DateOnly baseDate = new DateOnly(2026, 10, 1);

            var workoutLogs = new List<WorkoutLog>
            {
                new WorkoutLog { ClientId = clientId, LogDate = baseDate, CaloriesBurned = 200, ExerciseName = "Running" },
                new WorkoutLog { ClientId = clientId, LogDate = baseDate.AddDays(1), CaloriesBurned = 300, ExerciseName = "Cycling" }
            };

            // Act
            var aggregated = _progressService.AggregateWeeklyCalories(workoutLogs);

            // Assert (200 + 300 = 500 kcal)
            Assert.AreEqual(1, aggregated.Count);
            Assert.AreEqual(500, aggregated.First().TotalCaloriesBurned);
        }

        [TestMethod]
        public void GetAdherence_NoScheduledItems_ReturnsNoPlan()
        {
            // Arrange (Appendix C.3)[cite: 43]
            int scheduledCount = 0;
            int loggedCount = 0;

            // Act
            string adherenceResult = _progressService.CalculateAdherenceString(scheduledCount, loggedCount);

            // Assert
            Assert.AreEqual("No plan", adherenceResult);
        }

        [TestMethod]
        public void GetAdherence_ValidItems_CalculatesPercentageCorrectly()
        {
            int scheduledCount = 10;
            int loggedCount = 8;

            string adherenceResult = _progressService.CalculateAdherenceString(scheduledCount, loggedCount);

            Assert.AreEqual("80%", adherenceResult);
        }
    }
}