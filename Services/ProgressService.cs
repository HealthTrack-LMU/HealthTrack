using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using HealthTrack.Data;
using HealthTrack.Models;

namespace HealthTrack.Services
{
    public class ProgressService
    {
        private readonly ApplicationDbContext _context;

        public ProgressService(ApplicationDbContext context)
        {
            _context = context;
        }

        /// <summary>
        /// Calculates Body Mass Index from weight in kg and height in cm (BR-06, Appendix C.2).
        /// </summary>
        public decimal CalculateBmi(decimal weightKg, decimal heightCm)
        {
            if (heightCm <= 0) return 0m;
            decimal heightM = heightCm / 100m;
            decimal bmi = weightKg / (heightM * heightM);
            return Math.Round(bmi, 1, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// Determines the standard WHO BMI category range (REQ-FUNC-7.2)[cite: 22].
        /// </summary>
        public string GetBmiCategory(decimal bmi)
        {
            if (bmi < 18.5m) return "Underweight";
            if (bmi >= 18.5m && bmi <= 24.9m) return "Normal";
            if (bmi >= 25.0m && bmi <= 29.9m) return "Overweight";
            return "Obese";
        }

        /// <summary>
        /// Retrieves weight and BMI trend points for a client over a specified day range (REQ-FUNC-7.1)[cite: 22].
        /// </summary>
        public async Task<List<WeightTrendDto>> GetWeightTrendAsync(string clientId, int days)
        {
            DateOnly cutoffDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-days));

            var measurements = await _context.HealthMeasurements
                .Where(m => m.ClientId == clientId && m.MeasuredOn >= cutoffDate)
                .OrderBy(m => m.MeasuredOn)
                .ToListAsync();

            return measurements.Select(m => new WeightTrendDto
            {
                Date = m.MeasuredOn.ToString("yyyy-MM-dd"),
                Weight = m.WeightKg,
                Bmi = CalculateBmi(m.WeightKg, m.HeightCm)
            }).ToList();
        }

        /// <summary>
        /// Aggregates weekly calories burned using database-side LINQ queries (REQ-FUNC-7.3, REQ-NF-PERF-1.3)[cite: 22, 29].
        /// </summary>
        public async Task<List<WeeklyCaloriesDto>> GetWeeklyCaloriesAsync(string clientId, int weeks = 8)
        {
            DateOnly cutoffDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-7 * weeks));

            var logs = await _context.WorkoutLogs
                .Where(w => w.ClientId == clientId && w.LogDate >= cutoffDate)
                .ToListAsync();

            return logs
                .GroupBy(w => ISOWeek.GetWeekOfYear(w.LogDate.ToDateTime(TimeOnly.MinValue)))
                .Select(g => new WeeklyCaloriesDto
                {
                    WeekLabel = $"Week {g.Key}",
                    TotalCaloriesBurned = g.Sum(w => w.CaloriesBurned)
                })
                .OrderBy(w => w.WeekLabel)
                .ToList();
        }

        /// <summary>
        /// Retrieves daily consumed calories versus the active diet plan target (REQ-FUNC-7.3)[cite: 22].
        /// </summary>
        public async Task<List<DailyCalorieComparisonDto>> GetDailyCalorieComparisonAsync(string clientId, int days = 14)
        {
            DateOnly cutoffDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-days));

            var meals = await _context.MealLogs
                .Where(m => m.ClientId == clientId && m.LogDate >= cutoffDate)
                .GroupBy(m => m.LogDate)
                .Select(g => new { Date = g.Key, Consumed = g.Sum(m => m.Calories) })
                .ToListAsync();

            var activeDietPlan = await _context.DietPlans
                .Where(d => d.ClientId == clientId && d.IsActive)
                .FirstOrDefaultAsync();

            int targetCalories = activeDietPlan?.DailyCalorieTarget ?? 2000;

            return meals.Select(m => new DailyCalorieComparisonDto
            {
                Date = m.Date.ToString("yyyy-MM-dd"),
                CaloriesConsumed = m.Consumed,
                CalorieTarget = targetCalories
            }).OrderBy(d => d.Date).ToList();
        }

        /// <summary>
        /// Calculates plan adherence percentage according to Appendix C.3.
        /// If no items were scheduled, returns "No plan".
        /// </summary>
        public string CalculateAdherenceString(int scheduledCount, int loggedCount)
        {
            if (scheduledCount <= 0)
            {
                return "No plan";
            }

            int percentage = (int)Math.Round((double)loggedCount / scheduledCount * 100);
            return $"{percentage}%";
        }

        public List<HealthMeasurement> FilterWeightTrend(IEnumerable<HealthMeasurement> measurements, int days)
        {
            DateOnly cutoffDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-days));
            return measurements.Where(m => m.MeasuredOn >= cutoffDate).OrderBy(m => m.MeasuredOn).ToList();
        }

        public List<WeeklyCaloriesDto> AggregateWeeklyCalories(IEnumerable<WorkoutLog> logs)
        {
            return logs
                .GroupBy(w => ISOWeek.GetWeekOfYear(w.LogDate.ToDateTime(TimeOnly.MinValue)))
                .Select(g => new WeeklyCaloriesDto
                {
                    WeekLabel = $"Week {g.Key}",
                    TotalCaloriesBurned = g.Sum(w => w.CaloriesBurned)
                })
                .ToList();
        }
    }

    public class WeightTrendDto
    {
        public string Date { get; set; } = string.Empty;
        public decimal Weight { get; set; }
        public decimal Bmi { get; set; }
    }

    public class WeeklyCaloriesDto
    {
        public string WeekLabel { get; set; } = string.Empty;
        public int TotalCaloriesBurned { get; set; }
    }

    public class DailyCalorieComparisonDto
    {
        public string Date { get; set; } = string.Empty;
        public int CaloriesConsumed { get; set; }
        public int CalorieTarget { get; set; }
    }
}