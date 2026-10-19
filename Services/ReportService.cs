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
            var assignedClients = await _context.Users
                .Where(u => u.TrainerId == trainerId && u.IsActive)
                .ToListAsync();

            var reportList = new List<ClientPerformanceDto>();

            foreach (var client in assignedClients)
            {
                var workouts = await _context.WorkoutLogs
                    .Where(w => w.ClientId == client.Id && w.LogDate >= startDate && w.LogDate <= endDate)
                    .ToListAsync();

                int totalWorkouts = workouts.Count;
                int totalCaloriesBurned = workouts.Sum(w => w.CaloriesBurned);

                var measurements = await _context.HealthMeasurements
                    .Where(m => m.ClientId == client.Id && m.MeasuredOn >= startDate && m.MeasuredOn <= endDate)
                    .OrderBy(m => m.MeasuredOn)
                    .ToListAsync();

                decimal weightChange = 0m;
                if (measurements.Count >= 2)
                {
                    weightChange = measurements.Last().WeightKg - measurements.First().WeightKg;
                }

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

        public async Task<List<PopularRoutineDto>> GetPopularRoutinesAsync(string userId, bool isAdmin)
        {
            IQueryable<WorkoutLog> query = _context.WorkoutLogs;

            if (!isAdmin)
            {
                var assignedClientIds = await _context.Users
                    .Where(u => u.TrainerId == userId)
                    .Select(u => u.Id)
                    .ToListAsync();

                query = query.Where(w => assignedClientIds.Contains(w.ClientId));
            }

            var logs = await query.ToListAsync();
            return RankPopularRoutines(logs);
        }

        public static List<PopularRoutineDto> RankPopularRoutines(IEnumerable<WorkoutLog> logs)
        {
            return logs
                .GroupBy(w => w.ExerciseName)
                .Select(g => new PopularRoutineDto
                {
                    ExerciseName = g.Key,
                    Count = g.Count()
                })
                .OrderByDescending(r => r.Count)
                .ToList();
        }

        public async Task<EngagementStatsDto> GetEngagementStatsAsync()
        {
            DateTime oneWeekAgo = DateTime.UtcNow.AddDays(-7);

            int activeUsersPerWeek = await _context.Users
                .CountAsync(u => u.LastLoginAt >= oneWeekAgo);

            int totalActiveClients = await _context.Users
                .CountAsync(u => u.IsActive && u.TrainerId != null);

            int totalLogsThisWeek = await _context.WorkoutLogs
                .CountAsync(w => w.LogDate >= DateOnly.FromDateTime(oneWeekAgo));

            double avgLogsPerClient = totalActiveClients > 0 ? (double)totalLogsThisWeek / totalActiveClients : 0.0;

            var appointmentsPerTrainer = await _context.Appointments
                .GroupBy(a => a.ProviderId)
                .Select(g => new TrainerAppointmentCountDto
                {
                    TrainerId = g.Key,
                    AppointmentCount = g.Count()
                })
                .ToListAsync();

            return new EngagementStatsDto
            {
                ActiveUsersPerWeek = activeUsersPerWeek,
                AverageLogsPerActiveClient = Math.Round(avgLogsPerClient, 1),
                AppointmentsPerTrainer = appointmentsPerTrainer
            };
        }

        public static byte[] GenerateClientPerformanceCsv(IEnumerable<ClientPerformanceDto> data)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Client,Adherence,Weight Change,Workouts,Calories Burned");

            foreach (var item in data)
            {
                sb.AppendLine($"\"{item.ClientName}\",\"{item.Adherence}\",\"{item.WeightChange}\",{item.WorkoutsCount},{item.CaloriesBurned}");
            }

            return System.Text.Encoding.UTF8.GetBytes(sb.ToString());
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

    public class PopularRoutineDto
    {
        public string ExerciseName { get; set; } = string.Empty;
        public int Count { get; set; }
    }

    public class EngagementStatsDto
    {
        public int ActiveUsersPerWeek { get; set; }
        public double AverageLogsPerActiveClient { get; set; }
        public List<TrainerAppointmentCountDto> AppointmentsPerTrainer { get; set; } = new();
    }

    public class TrainerAppointmentCountDto
    {
        public string TrainerId { get; set; } = string.Empty;
        public int AppointmentCount { get; set; }
    }
}