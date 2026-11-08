using System.Globalization;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

/// <summary>
/// Read-only progress figures for one Client: weight and BMI trend, weekly and daily calories, and plan adherence
/// (REQ-FUNC-7.1 to 7.4). Every method filters by the clientId it is given; sums are computed in the database.
/// </summary>
public class ProgressService
{
    private static readonly int[] AllowedTrendDays = [30, 90, 365];

    private readonly ApplicationDbContext _context;
    private readonly TimeProvider _timeProvider;

    public ProgressService(ApplicationDbContext context, TimeProvider timeProvider)
    {
        _context = context;
        _timeProvider = timeProvider;
    }

    // Local date, the same convention as NotInFutureAttribute (DateTime.Today), so a log dated today is never "future".
    private DateOnly Today => DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);

    /// <summary>
    /// The Client dashboard tiles (REQ-FUNC-2.2, 2.3): latest reading, 30-day weight change (null with fewer than two points),
    /// calories burned over today and the previous 6 days, calories eaten today, and the diet target covering today
    /// (an active plan first, then the one that started last; null when none). Sums run in SQL.
    /// </summary>
    public async Task<ClientTilesDto> GetDashboardTilesAsync(string clientId)
    {
        var today = Today;
        var weekStart = today.AddDays(-6);

        var current = await GetCurrentBmiAsync(clientId);
        var trend = await GetWeightTrendAsync(clientId, 30);
        decimal? change = trend.Count >= 2 ? trend[^1].Weight - trend[0].Weight : null;

        var burned = await _context.WorkoutLogs.AsNoTracking()
            .Where(w => w.ClientId == clientId && w.LogDate >= weekStart && w.LogDate <= today)
            .SumAsync(w => (int?)w.CaloriesBurned) ?? 0;

        var eaten = await _context.MealLogs.AsNoTracking()
            .Where(m => m.ClientId == clientId && m.LogDate == today)
            .SumAsync(m => (int?)m.Calories) ?? 0;

        var target = await _context.DietPlans.AsNoTracking()
            .Where(p => p.ClientId == clientId && p.StartDate <= today && p.EndDate >= today)
            .OrderByDescending(p => p.IsActive).ThenByDescending(p => p.StartDate).ThenByDescending(p => p.Id)
            .Select(p => (int?)p.DailyCalorieTarget)
            .FirstOrDefaultAsync();

        return new ClientTilesDto(current, change, burned, eaten, target);
    }

    /// <summary>
    /// The Trainer dashboard table (REQ-FUNC-3.1, BR-03): every Client assigned to this Trainer, deactivated ones included
    /// (BR-09), by name. One query returns the rows with scalar subqueries for the newest measurement, the last activity
    /// date and the newest active workout plan covering today, so no log or measurement row is loaded. BMI is computed from
    /// the newest measurement. Then the 7-day adherence (today and the previous 6 days, as on the Client dashboard) is
    /// asked once per ACTIVE Client; deactivated Clients get none.
    /// </summary>
    public async Task<List<AssignedClientSummary>> GetAssignedClientSummariesAsync(string trainerId, DateOnly today)
    {
        var rows = await _context.Users.AsNoTracking()
            .Where(u => u.TrainerId == trainerId)
            .OrderBy(u => u.FullName).ThenBy(u => u.Id)
            .Select(u => new
            {
                u.Id,
                u.FullName,
                u.IsActive,
                Weight = _context.HealthMeasurements.Where(m => m.ClientId == u.Id)
                    .OrderByDescending(m => m.MeasuredOn).ThenByDescending(m => m.Id).Select(m => (decimal?)m.WeightKg).FirstOrDefault(),
                Height = _context.HealthMeasurements.Where(m => m.ClientId == u.Id)
                    .OrderByDescending(m => m.MeasuredOn).ThenByDescending(m => m.Id).Select(m => (decimal?)m.HeightCm).FirstOrDefault(),
                LastWorkout = _context.WorkoutLogs.Where(l => l.ClientId == u.Id).Max(l => (DateOnly?)l.LogDate),
                LastMeal = _context.MealLogs.Where(l => l.ClientId == u.Id).Max(l => (DateOnly?)l.LogDate),
                LastMeasurement = _context.HealthMeasurements.Where(m => m.ClientId == u.Id).Max(m => (DateOnly?)m.MeasuredOn),
                PlanTitle = _context.WorkoutPlans
                    .Where(p => p.ClientId == u.Id && p.IsActive && p.StartDate <= today && p.EndDate >= today)
                    .OrderByDescending(p => p.StartDate).ThenByDescending(p => p.Id).Select(p => p.Title).FirstOrDefault()
            })
            .ToListAsync();

        var result = new List<AssignedClientSummary>(rows.Count);
        foreach (var row in rows)
        {
            decimal? bmi = row.Weight is { } weight && row.Height is { } height ? HealthMeasurement.CalculateBmi(weight, height) : null;
            var last = new[] { row.LastWorkout, row.LastMeal, row.LastMeasurement }.Max();
            var adherence = row.IsActive ? await GetAdherenceAsync(row.Id, today.AddDays(-6), today) : null;

            result.Add(new AssignedClientSummary(
                row.Id, row.FullName, row.IsActive, row.PlanTitle, row.Weight, bmi, bmi is { } b ? GetBmiCategory(b) : null, last, adherence));
        }

        return result;
    }

    /// <summary>BMI from weight in kg and height in cm (BR-06, Appendix C.2); the one formula lives on HealthMeasurement.</summary>
    public decimal CalculateBmi(decimal weightKg, decimal heightCm) => HealthMeasurement.CalculateBmi(weightKg, heightCm);

    /// <summary>WHO BMI category of a rounded BMI (REQ-FUNC-7.2).</summary>
    public string GetBmiCategory(decimal bmi) => bmi switch
    {
        < 18.5m => "Underweight",
        < 25.0m => "Normal",
        < 30.0m => "Overweight",
        _ => "Obese"
    };

    /// <summary>
    /// Weight and BMI points for the last 30, 90 or 365 days up to today, oldest first (REQ-FUNC-7.1, 7.2).
    /// The day <c>today - days</c> is included. Throws ArgumentOutOfRangeException for any other range.
    /// </summary>
    public async Task<List<WeightTrendDto>> GetWeightTrendAsync(string clientId, int days)
    {
        if (!AllowedTrendDays.Contains(days))
        {
            throw new ArgumentOutOfRangeException(nameof(days), days, "The range must be 30, 90 or 365 days.");
        }

        var today = Today;
        var from = today.AddDays(-days);

        var rows = await _context.HealthMeasurements
            .AsNoTracking()
            .Where(m => m.ClientId == clientId && m.MeasuredOn >= from && m.MeasuredOn <= today)
            .OrderBy(m => m.MeasuredOn).ThenBy(m => m.Id)
            .Select(m => new { m.MeasuredOn, m.WeightKg, m.HeightCm })
            .ToListAsync();

        return rows.Select(m =>
        {
            var bmi = HealthMeasurement.CalculateBmi(m.WeightKg, m.HeightCm);
            return new WeightTrendDto
            {
                Date = m.MeasuredOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Weight = m.WeightKg,
                Bmi = bmi,
                Category = GetBmiCategory(bmi)
            };
        }).ToList();
    }

    /// <summary>The Client's latest measurement ever as a BMI reading, or null when none exists.</summary>
    public async Task<CurrentBmiDto?> GetCurrentBmiAsync(string clientId)
    {
        var latest = await _context.HealthMeasurements
            .AsNoTracking()
            .Where(m => m.ClientId == clientId)
            .OrderByDescending(m => m.MeasuredOn).ThenByDescending(m => m.Id)
            .Select(m => new { m.MeasuredOn, m.WeightKg, m.HeightCm })
            .FirstOrDefaultAsync();

        if (latest is null)
        {
            return null;
        }

        var bmi = HealthMeasurement.CalculateBmi(latest.WeightKg, latest.HeightCm);
        return new CurrentBmiDto
        {
            MeasuredOn = latest.MeasuredOn,
            WeightKg = latest.WeightKg,
            HeightCm = latest.HeightCm,
            Bmi = bmi,
            Category = GetBmiCategory(bmi)
        };
    }

    /// <summary>
    /// Calories burned per Monday-start week for the last <paramref name="weeks"/> weeks including this one
    /// (REQ-FUNC-7.3, REQ-NF-PERF-1.3). Weeks without logs are zero-filled; an empty list means no logs at all.
    /// </summary>
    public async Task<List<WeeklyCaloriesDto>> GetWeeklyCaloriesAsync(string clientId, int weeks = 8)
    {
        var today = Today;
        var windowStart = MondayOf(today).AddDays(-7 * (weeks - 1));

        // The database sums each day; only these few rows are bucketed into weeks here.
        var daily = await _context.WorkoutLogs
            .AsNoTracking()
            .Where(w => w.ClientId == clientId && w.LogDate >= windowStart && w.LogDate <= today)
            .GroupBy(w => w.LogDate)
            .Select(g => new { Date = g.Key, Total = g.Sum(w => w.CaloriesBurned) })
            .ToListAsync();

        if (daily.Count == 0)
        {
            return [];
        }

        var byWeek = daily.GroupBy(d => MondayOf(d.Date)).ToDictionary(g => g.Key, g => g.Sum(d => d.Total));

        var result = new List<WeeklyCaloriesDto>();
        for (var week = windowStart; week <= today; week = week.AddDays(7))
        {
            result.Add(new WeeklyCaloriesDto
            {
                WeekStart = week,
                WeekLabel = week.ToString("dd MMM", CultureInfo.InvariantCulture),
                TotalCaloriesBurned = byWeek.GetValueOrDefault(week)
            });
        }

        return result;
    }

    /// <summary>
    /// Calories eaten per day against the diet plan target for the last <paramref name="days"/> days ending today
    /// (REQ-FUNC-7.3). Every day is returned; the target is null when no plan covers the day. Empty when no meals were logged.
    /// </summary>
    public async Task<List<DailyCalorieComparisonDto>> GetDailyCalorieComparisonAsync(string clientId, int days = 14)
    {
        var today = Today;
        var windowStart = today.AddDays(-(days - 1));

        var consumed = await _context.MealLogs
            .AsNoTracking()
            .Where(m => m.ClientId == clientId && m.LogDate >= windowStart && m.LogDate <= today)
            .GroupBy(m => m.LogDate)
            .Select(g => new { Date = g.Key, Total = g.Sum(m => m.Calories) })
            .ToListAsync();

        if (consumed.Count == 0)
        {
            return [];
        }

        var plans = await _context.DietPlans
            .AsNoTracking()
            .Where(p => p.ClientId == clientId && p.StartDate <= today && p.EndDate >= windowStart)
            .Select(p => new { p.StartDate, p.EndDate, p.IsActive, p.DailyCalorieTarget })
            .ToListAsync();

        var totals = consumed.ToDictionary(c => c.Date, c => c.Total);
        var result = new List<DailyCalorieComparisonDto>();
        for (var day = windowStart; day <= today; day = day.AddDays(1))
        {
            // Prefer an active plan, then the one that started last.
            var plan = plans
                .Where(p => p.StartDate <= day && day <= p.EndDate)
                .OrderByDescending(p => p.IsActive).ThenByDescending(p => p.StartDate)
                .FirstOrDefault();

            result.Add(new DailyCalorieComparisonDto
            {
                Date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                CaloriesConsumed = totals.GetValueOrDefault(day),
                CalorieTarget = plan?.DailyCalorieTarget
            });
        }

        return result;
    }

    /// <summary>
    /// Plan adherence for a period (REQ-FUNC-7.4, Appendix C.3). A scheduled occurrence is a plan item on a date inside its
    /// plan (archived plans included) and the period, up to today; it is done when a log is linked to that item on that date.
    /// </summary>
    public async Task<AdherenceResult> GetAdherenceAsync(string clientId, DateOnly from, DateOnly to)
    {
        if (from > to)
        {
            throw new ArgumentException("The start of the period must not be after its end.", nameof(from));
        }

        var last = to < Today ? to : Today;
        if (from > last)
        {
            return BuildAdherence(0, 0);
        }

        var workoutItems = await _context.WorkoutPlanItems
            .AsNoTracking()
            .Where(i => i.WorkoutPlan.ClientId == clientId && i.WorkoutPlan.StartDate <= last && i.WorkoutPlan.EndDate >= from)
            .Select(i => new { i.Id, i.DayOfWeek, i.WorkoutPlan.StartDate, i.WorkoutPlan.EndDate })
            .ToListAsync();

        var dietItems = await _context.DietPlanItems
            .AsNoTracking()
            .Where(i => i.DietPlan.ClientId == clientId && i.DietPlan.StartDate <= last && i.DietPlan.EndDate >= from)
            .Select(i => new { i.Id, i.DietPlan.StartDate, i.DietPlan.EndDate })
            .ToListAsync();

        var workoutDone = (await _context.WorkoutLogs
            .AsNoTracking()
            .Where(w => w.ClientId == clientId && w.WorkoutPlanItemId != null && w.LogDate >= from && w.LogDate <= last)
            .Select(w => new { Item = w.WorkoutPlanItemId!.Value, w.LogDate })
            .Distinct()
            .ToListAsync()).Select(x => (x.Item, x.LogDate)).ToHashSet();

        var mealDone = (await _context.MealLogs
            .AsNoTracking()
            .Where(m => m.ClientId == clientId && m.DietPlanItemId != null && m.LogDate >= from && m.LogDate <= last)
            .Select(m => new { Item = m.DietPlanItemId!.Value, m.LogDate })
            .Distinct()
            .ToListAsync()).Select(x => (x.Item, x.LogDate)).ToHashSet();

        var scheduled = 0;
        var done = 0;

        foreach (var item in workoutItems)
        {
            foreach (var day in DaysBetween(Max(item.StartDate, from), Min(item.EndDate, last)))
            {
                if (day.DayOfWeek != item.DayOfWeek)
                {
                    continue;
                }

                scheduled++;
                if (workoutDone.Contains((item.Id, day)))
                {
                    done++;
                }
            }
        }

        foreach (var item in dietItems)
        {
            foreach (var day in DaysBetween(Max(item.StartDate, from), Min(item.EndDate, last)))
            {
                scheduled++;
                if (mealDone.Contains((item.Id, day)))
                {
                    done++;
                }
            }
        }

        return BuildAdherence(scheduled, done);
    }

    private static AdherenceResult BuildAdherence(int scheduled, int done)
    {
        if (scheduled <= 0)
        {
            return new AdherenceResult { Scheduled = 0, Done = done, Percentage = null, Display = "No plan" };
        }

        var percentage = (int)Math.Clamp(Math.Round(done / (double)scheduled * 100, MidpointRounding.AwayFromZero), 0, 100);
        return new AdherenceResult { Scheduled = scheduled, Done = done, Percentage = percentage, Display = $"{percentage}%" };
    }

    private static DateOnly MondayOf(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    private static IEnumerable<DateOnly> DaysBetween(DateOnly start, DateOnly end)
    {
        for (var day = start; day <= end; day = day.AddDays(1))
        {
            yield return day;
        }
    }
}

/// <summary>
/// The four Client dashboard tiles (REQ-FUNC-2.2, 2.3): latest reading, 30-day change, calories burned over the last
/// 7 days, calories eaten today and the diet target covering today (null when none).
/// </summary>
public sealed record ClientTilesDto(CurrentBmiDto? Current, decimal? WeightChange30Days, int CaloriesBurned7Days, int CaloriesToday, int? CalorieTarget);

/// <summary>
/// One row of the Trainer dashboard table (REQ-FUNC-3.1). The Bmi is computed from the newest measurement, never stored.
/// Adherence is null for a deactivated Client (not computed).
/// </summary>
public sealed record AssignedClientSummary(
    string Id, string Name, bool IsActive, string? PlanTitle,
    decimal? WeightKg, decimal? Bmi, string? BmiCategory, DateOnly? LastActivity, AdherenceResult? Adherence);

/// <summary>One weight reading with its BMI and category.</summary>
public class WeightTrendDto
{
    public string Date { get; set; } = string.Empty;
    public decimal Weight { get; set; }
    public decimal Bmi { get; set; }
    public string Category { get; set; } = string.Empty;
}

/// <summary>Calories burned in one Monday-start week.</summary>
public class WeeklyCaloriesDto
{
    public DateOnly WeekStart { get; set; }
    public string WeekLabel { get; set; } = string.Empty;
    public int TotalCaloriesBurned { get; set; }
}

/// <summary>Calories eaten on one day against the plan target (null when no plan covers the day).</summary>
public class DailyCalorieComparisonDto
{
    public string Date { get; set; } = string.Empty;
    public int CaloriesConsumed { get; set; }
    public int? CalorieTarget { get; set; }
}

/// <summary>The latest measurement as a BMI reading.</summary>
public class CurrentBmiDto
{
    public DateOnly MeasuredOn { get; set; }
    public decimal WeightKg { get; set; }
    public decimal HeightCm { get; set; }
    public decimal Bmi { get; set; }
    public string Category { get; set; } = string.Empty;
}

/// <summary>Scheduled and done plan occurrences; Percentage is null when nothing was scheduled.</summary>
public class AdherenceResult
{
    public int Scheduled { get; set; }
    public int Done { get; set; }
    public int? Percentage { get; set; }
    public string Display { get; set; } = string.Empty;
}
