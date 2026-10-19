using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using HealthTrack.Data;
using HealthTrack.Models;

namespace HealthTrack.Services
{
    public class ReportService
    {
        private readonly ApplicationDbContext _context;
        private readonly ProgressService _progressService;

        public ReportService(ApplicationDbContext context, ProgressService progressService)
        {
            _context = context;
            _progressService = progressService;
        }

        public async Task<List<ClientPerformanceDto>> GetClientPerformanceReportAsync(string trainerId, DateOnly startDate, DateOnly endDate)
        {
            // Fetch only assigned clients for this trainer (BR-03)[cite: 10]
            var assignedClients = await _context.Users
                .Where(u => u.TrainerId == trainerId && u.IsActive)
                .ToListAsync();

            var reportList = new List<ClientPerformanceDto>();

            foreach (var client in assignedClients)
            {
                // Total workouts and calories burned in period
                var workouts = await _context.WorkoutLogs
                    .Where(w => w.ClientId == client.Id && w.LogDate >= startDate && w.LogDate <= endDate)
                    .ToListAsync();

                int totalWorkouts = workouts.Count;
                int totalCaloriesBurned = workouts.Sum(w => w.CaloriesBurned);

                // Weight change calculation (latest weight in period vs earliest weight in period)
                var measurements = await _context.HealthMeasurements
                    .Where(m => m.ClientId == client.Id && m.MeasuredOn >= startDate && m.MeasuredOn <= endDate)
                    .OrderBy(m => m.MeasuredOn)
                    .ToListAsync();

                decimal weightChange = 0m;
                if (measurements.Count >= 2)
                {
                    weightChange = measurements.Last().WeightKg - measurements.First().WeightKg;
                }

                // Adherence calculation
                var planItemsCount = await _context.WorkoutPlanItems
                    .Include(p => p.WorkoutPlan)
                    .Where(p => p.WorkoutPlan.ClientId == client.Id && p.WorkoutPlan.IsActive)
                    .CountAsync();

                var loggedPlanItemsCount = workouts.Count(w => w.WorkoutPlanItemId != null);
                string adherence = _progressService.CalculateAdherenceString(planItemsCount, loggedPlanItemsCount);

                reportList.Add(new ClientPerformanceDto
                {
                    ClientName = client.FullName,
                    Adherence = adherence,
                    WeightChange = $"{weightChange:+#,##0.0;-#,##0.0;0.0} kg",
                    WorkoutsCount = totalWorkouts,
                    CaloriesBurned = totalCaloriesBurned
                });
            }

            return reportList;
        }
    }

    public class ClientPerformanceDto
    {
        public string ClientName { get; set; } = string.Empty;
        public string Adherence { get; set; } = string.Empty;
        public string WeightChange { get; set; } = string.Empty;
        public int WorkoutsCount { get; set; }
        public int CaloriesBurned { get; set; }
    }
}