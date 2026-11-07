using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

public class ReportService(ApplicationDbContext context, ProgressService progress, IAccessScopeService scope)
{
    /// <summary>
    /// Performance of every Client currently assigned to the signed-in Trainer, deactivated ones included (REQ-FUNC-7.4, BR-03, BR-09).
    /// Empty for anyone who is not a Trainer; an Administrator never gets per-client rows (BR-08). Dates are inclusive.
    /// </summary>
    public async Task<List<ClientPerformanceDto>> GetClientPerformanceAsync(DateOnly from, DateOnly to)
    {
        if (!scope.IsTrainer)
        {
            return [];
        }

        var clients = await context.Users.AsNoTracking()
            .Where(u => u.TrainerId == scope.UserId)
            .OrderBy(u => u.FullName).ThenBy(u => u.Id)
            .Select(u => new { u.Id, u.FullName, u.IsActive })
            .ToListAsync();

        if (clients.Count == 0)
        {
            return [];
        }

        // One grouped query for workouts and calories, one ordered projection for weights; both scoped to assigned Clients in SQL.
        var workouts = (await scope.ScopeToCurrentUser(context.WorkoutLogs.AsNoTracking().Where(w => w.LogDate >= from && w.LogDate <= to), w => w.ClientId)
            .GroupBy(w => w.ClientId)
            .Select(g => new { ClientId = g.Key, Count = g.Count(), Calories = g.Sum(w => w.CaloriesBurned) })
            .ToListAsync()).ToDictionary(x => x.ClientId);

        var weights = (await scope.ScopeToCurrentUser(context.HealthMeasurements.AsNoTracking().Where(m => m.MeasuredOn >= from && m.MeasuredOn <= to), m => m.ClientId)
            .OrderBy(m => m.MeasuredOn).ThenBy(m => m.Id)
            .Select(m => new { m.ClientId, m.WeightKg })
            .ToListAsync()).GroupBy(m => m.ClientId).ToDictionary(g => g.Key, g => g.Select(m => m.WeightKg).ToList());

        var rows = new List<ClientPerformanceDto>();
        foreach (var client in clients)
        {
            // The only per-client call: one tested adherence implementation, bounded by this Trainer's own client count.
            var adherence = await progress.GetAdherenceAsync(client.Id, from, to);
            weights.TryGetValue(client.Id, out var series);
            workouts.TryGetValue(client.Id, out var work);

            rows.Add(new ClientPerformanceDto
            {
                ClientName = client.FullName,
                IsActive = client.IsActive,
                AdherencePercentage = adherence.Percentage,
                AdherenceDisplay = adherence.Display,
                WeightChangeKg = series is { Count: >= 2 } ? series[^1] - series[0] : null,
                WorkoutsCount = work?.Count ?? 0,
                CaloriesBurned = work?.Calories ?? 0
            });
        }

        return rows;
    }

    /// <summary>
    /// Most logged exercises (top 10) and plan counts for the period (REQ-FUNC-7.5). A Trainer sees their assigned Clients' data;
    /// an Administrator sees system-wide totals, and only grouped counts are ever read (BR-08). Empty for everyone else.
    /// </summary>
    public async Task<PopularRoutinesReportDto> GetPopularRoutinesAsync(DateOnly from, DateOnly to)
    {
        IQueryable<WorkoutLog> logs;
        IQueryable<WorkoutPlan> workoutPlans;
        IQueryable<DietPlan> dietPlans;

        if (scope.IsAdministrator)
        {
            logs = context.WorkoutLogs;
            workoutPlans = context.WorkoutPlans;
            dietPlans = context.DietPlans;
        }
        else if (scope.IsTrainer)
        {
            logs = scope.ScopeToCurrentUser(context.WorkoutLogs, l => l.ClientId);
            workoutPlans = scope.ScopeToCurrentUser(context.WorkoutPlans, p => p.ClientId);
            dietPlans = scope.ScopeToCurrentUser(context.DietPlans, p => p.ClientId);
        }
        else
        {
            return new PopularRoutinesReportDto();
        }

        var exercises = await logs.AsNoTracking()
            .Where(l => l.LogDate >= from && l.LogDate <= to)
            .GroupBy(l => l.ExerciseName)
            .Select(g => new { ExerciseName = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count).ThenBy(x => x.ExerciseName)
            .Take(10)
            .ToListAsync();

        var workoutCount = await workoutPlans.AsNoTracking().CountAsync(p => p.StartDate <= to && p.EndDate >= from);
        var dietCount = await dietPlans.AsNoTracking().CountAsync(p => p.StartDate <= to && p.EndDate >= from);

        return new PopularRoutinesReportDto
        {
            Exercises = exercises.Select(x => new PopularRoutineDto { ExerciseName = x.ExerciseName, Count = x.Count }).ToList(),
            PlanTypes = new[] { new PlanTypeCountDto { PlanType = "Workout", Count = workoutCount }, new PlanTypeCountDto { PlanType = "Diet", Count = dietCount } }
                .Where(p => p.Count > 0).OrderByDescending(p => p.Count).ThenBy(p => p.PlanType).ToList()
        };
    }

    /// <summary>
    /// Weekly activity and appointments per trainer for the period (REQ-FUNC-7.6). Administrators only; empty for everyone else.
    /// Weeks start on Monday and are UTC (audit times are UTC); events outside [from, to] are ignored, so the first and last
    /// week can be partial. Per-client rows exist only inside this method; the result holds totals (BR-08).
    /// </summary>
    public async Task<EngagementStatsDto> GetEngagementAsync(DateOnly from, DateOnly to)
    {
        var result = new EngagementStatsDto();
        if (!scope.IsAdministrator)
        {
            return result;
        }

        var fromUtc = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var toUtc = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        // Distinct (user, login day) pairs; failed and locked-out attempts have other Action values.
        var logins = (await context.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "Login" && a.UserId != null && a.CreatedAt >= fromUtc && a.CreatedAt < toUtc)
            .Select(a => new { UserId = a.UserId!, Day = a.CreatedAt.Date })
            .Distinct()
            .ToListAsync()).Select(x => (x.UserId, Day: DateOnly.FromDateTime(x.Day))).ToList();

        var loginUsers = logins.Select(l => l.UserId).Distinct().ToList();
        var clientIds = loginUsers.Count == 0
            ? []
            : (await (from ur in context.UserRoles
                      join r in context.Roles on ur.RoleId equals r.Id
                      where r.Name == AppRoles.Client && loginUsers.Contains(ur.UserId)
                      select ur.UserId).ToListAsync()).ToHashSet();

        // Logs per (client, day) for the clients who logged in during the period, from the three tables.
        var perDay = new Dictionary<(string Client, DateOnly Day), int>();
        if (clientIds.Count > 0)
        {
            var ids = clientIds.ToList();
            var workouts = await context.WorkoutLogs.AsNoTracking().Where(x => ids.Contains(x.ClientId) && x.LogDate >= from && x.LogDate <= to)
                .GroupBy(x => new { x.ClientId, x.LogDate }).Select(g => new { g.Key.ClientId, Day = g.Key.LogDate, Count = g.Count() }).ToListAsync();
            var meals = await context.MealLogs.AsNoTracking().Where(x => ids.Contains(x.ClientId) && x.LogDate >= from && x.LogDate <= to)
                .GroupBy(x => new { x.ClientId, x.LogDate }).Select(g => new { g.Key.ClientId, Day = g.Key.LogDate, Count = g.Count() }).ToListAsync();
            var measurements = await context.HealthMeasurements.AsNoTracking().Where(x => ids.Contains(x.ClientId) && x.MeasuredOn >= from && x.MeasuredOn <= to)
                .GroupBy(x => new { x.ClientId, x.MeasuredOn }).Select(g => new { g.Key.ClientId, Day = g.Key.MeasuredOn, Count = g.Count() }).ToListAsync();

            foreach (var row in workouts.Concat(meals).Concat(measurements))
            {
                perDay[(row.ClientId, row.Day)] = perDay.GetValueOrDefault((row.ClientId, row.Day)) + row.Count;
            }
        }

        for (var week = from.AddDays(-(((int)from.DayOfWeek + 6) % 7)); week <= to; week = week.AddDays(7))
        {
            var weekEnd = week.AddDays(6);
            var users = logins.Where(l => l.Day >= week && l.Day <= weekEnd).Select(l => l.UserId).Distinct().ToList();
            var activeClients = users.Where(clientIds.Contains).ToList();
            var totalLogs = perDay.Where(p => p.Key.Day >= week && p.Key.Day <= weekEnd && activeClients.Contains(p.Key.Client)).Sum(p => p.Value);

            result.Weeks.Add(new WeeklyEngagementDto
            {
                WeekStart = week,
                ActiveUsers = users.Count,
                ActiveClients = activeClients.Count,
                AverageLogsPerActiveClient = activeClients.Count == 0 ? 0m : Math.Round((decimal)totalLogs / activeClients.Count, 1, MidpointRounding.AwayFromZero)
            });
        }

        var trainers = await (from ur in context.UserRoles
                              join r in context.Roles on ur.RoleId equals r.Id
                              where r.Name == AppRoles.Trainer
                              join u in context.Users on ur.UserId equals u.Id
                              select new { u.Id, u.FullName }).Distinct().ToListAsync();
        var appointments = (await context.Appointments.AsNoTracking()
            .Where(a => a.StartUtc >= fromUtc && a.StartUtc < toUtc)
            .GroupBy(a => a.ProviderId)
            .Select(g => new { ProviderId = g.Key, Count = g.Count() })
            .ToListAsync()).ToDictionary(x => x.ProviderId, x => x.Count);

        result.Trainers = trainers
            .Select(t => new TrainerAppointmentCountDto { TrainerName = t.FullName, AppointmentCount = appointments.GetValueOrDefault(t.Id) })
            .OrderByDescending(t => t.AppointmentCount).ThenBy(t => t.TrainerName)
            .ToList();

        return result;
    }

    /// <summary>CSV of the Trainer's client performance table (REQ-FUNC-7.7). Adherence and weight change are numbers, or the text "No plan" / "n/a".</summary>
    public static byte[] GenerateClientPerformanceCsv(IEnumerable<ClientPerformanceDto> data) =>
        CsvWriter.Write(
            ["Client", "Account", "Adherence (%)", "Weight change (kg)", "Workouts", "Calories burned"],
            data.Select(c => new object?[]
            {
                c.ClientName,
                c.IsActive ? "Active" : "Deactivated",
                c.AdherencePercentage is { } percentage ? percentage : "No plan",
                c.WeightChangeKg is { } kg ? kg : "n/a",
                c.WorkoutsCount,
                c.CaloriesBurned
            }));

    /// <summary>CSV of the popular routines report: exercise rows (ranked), then plan type rows. Aggregate only.</summary>
    public static byte[] GeneratePopularRoutinesCsv(PopularRoutinesReportDto report) =>
        CsvWriter.Write(
            ["Section", "Name", "Count"],
            report.Exercises.Select(e => new object?[] { "Exercise", e.ExerciseName, e.Count })
                .Concat(report.PlanTypes.Select(p => new object?[] { "Plan type", p.PlanType, p.Count })));

    /// <summary>
    /// CSV of the engagement report. Two sections share one table: "Week" rows fill the three weekly figures,
    /// "Trainer" rows fill only Appointments, so a single header describes both.
    /// </summary>
    public static byte[] GenerateEngagementCsv(EngagementStatsDto stats) =>
        CsvWriter.Write(
            ["Section", "Label", "Active users", "Active clients", "Avg logs per active client", "Appointments"],
            stats.Weeks.Select(w => new object?[] { "Week", w.WeekStart, w.ActiveUsers, w.ActiveClients, w.AverageLogsPerActiveClient, null })
                .Concat(stats.Trainers.Select(t => new object?[] { "Trainer", t.TrainerName, null, null, null, t.AppointmentCount })));
}

/// <summary>One assigned Client's figures for the period (REQ-FUNC-7.4).</summary>
public class ClientPerformanceDto
{
    public string ClientName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public int? AdherencePercentage { get; set; }
    public string AdherenceDisplay { get; set; } = "No plan";
    public decimal? WeightChangeKg { get; set; }
    public int WorkoutsCount { get; set; }
    public int CaloriesBurned { get; set; }

    /// <summary>Signed weight change such as "+0.8 kg", or "n/a" when fewer than two measurements exist.</summary>
    public string WeightChangeDisplay => WeightChangeKg is { } kg
        ? kg.ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture) + " kg"
        : "n/a";
}

public class PopularRoutineDto
{
    public string ExerciseName { get; set; } = string.Empty;
    public int Count { get; set; }
}

/// <summary>Number of plans of one type ("Workout" or "Diet") in the period.</summary>
public class PlanTypeCountDto
{
    public string PlanType { get; set; } = string.Empty;
    public int Count { get; set; }
}

/// <summary>Aggregate routine popularity; carries no Client identity (BR-08).</summary>
public class PopularRoutinesReportDto
{
    public List<PopularRoutineDto> Exercises { get; set; } = new();
    public List<PlanTypeCountDto> PlanTypes { get; set; } = new();
}

/// <summary>Activity of one Monday-start week; totals only (BR-08).</summary>
public class WeeklyEngagementDto
{
    public DateOnly WeekStart { get; set; }
    public int ActiveUsers { get; set; }
    public int ActiveClients { get; set; }
    public decimal AverageLogsPerActiveClient { get; set; }
}

public class EngagementStatsDto
{
    public List<WeeklyEngagementDto> Weeks { get; set; } = new();
    public List<TrainerAppointmentCountDto> Trainers { get; set; } = new();
}

public class TrainerAppointmentCountDto
{
    public string TrainerName { get; set; } = string.Empty;
    public int AppointmentCount { get; set; }
}
