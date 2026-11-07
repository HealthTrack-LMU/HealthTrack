using HealthTrack.Services;

namespace HealthTrack.ViewModels;

/// <summary>An inclusive date range for a report (both ends count).</summary>
public sealed record ReportPeriod(DateOnly From, DateOnly To)
{
    /// <summary>Longest period a report accepts, in days.</summary>
    public const int MaxDays = 366;

    /// <summary>Default length when the caller gives no dates (30 days including the last one).</summary>
    public const int DefaultDays = 30;

    /// <summary>
    /// Fills in missing dates (to = today, from = 29 days before to) and validates the range.
    /// Returns the period, or an error message when from is after to or the span exceeds 366 days.
    /// </summary>
    public static (ReportPeriod? Period, string? Error) Resolve(DateOnly? from, DateOnly? to, DateOnly today)
    {
        var end = to ?? today;
        var start = from ?? end.AddDays(-(DefaultDays - 1));

        if (start > end)
        {
            return (null, "The start date must not be after the end date.");
        }

        if (end.DayNumber - start.DayNumber + 1 > MaxDays)
        {
            return (null, $"The period must not be longer than {MaxDays} days.");
        }

        return (new ReportPeriod(start, end), null);
    }
}

/// <summary>Trainer performance table (REQ-FUNC-7.4).</summary>
public class PerformanceReportViewModel
{
    public required ReportPeriod Period { get; init; }
    public List<ClientPerformanceDto> Rows { get; init; } = [];
    public string? Error { get; init; }

    /// <summary>True when the Trainer has at least one assigned Client.</summary>
    public bool HasClients => Rows.Count > 0;

    /// <summary>True when at least one row has a workout, a weight change or an adherence figure.</summary>
    public bool HasActivity => Rows.Any(r => r.WorkoutsCount > 0 || r.WeightChangeKg is not null || r.AdherencePercentage is not null);
}

/// <summary>Most popular routines and plan types (REQ-FUNC-7.5).</summary>
public class RoutinesReportViewModel
{
    public required ReportPeriod Period { get; init; }
    public PopularRoutinesReportDto Report { get; init; } = new();
    public string? Error { get; init; }

    public bool HasData => Report.Exercises.Count > 0 || Report.PlanTypes.Count > 0;

    /// <summary>Labels and counts of the exercise bar chart.</summary>
    public object ChartData => new
    {
        labels = Report.Exercises.Select(e => e.ExerciseName),
        values = Report.Exercises.Select(e => e.Count)
    };
}

/// <summary>System engagement for Administrators (REQ-FUNC-7.6).</summary>
public class EngagementReportViewModel
{
    public required ReportPeriod Period { get; init; }
    public EngagementStatsDto Stats { get; init; } = new();
    public string? Error { get; init; }

    public bool HasData => Stats.Weeks.Any(w => w.ActiveUsers > 0) || Stats.Trainers.Any(t => t.AppointmentCount > 0);

    public WeeklyEngagementDto? LatestWeek => Stats.Weeks.Count > 0 ? Stats.Weeks[^1] : null;

    public int TotalAppointments => Stats.Trainers.Sum(t => t.AppointmentCount);

    /// <summary>Appointments divided by the number of trainers, one decimal; 0 when there are no trainers.</summary>
    public decimal AverageAppointmentsPerTrainer =>
        Stats.Trainers.Count == 0 ? 0m : Math.Round((decimal)TotalAppointments / Stats.Trainers.Count, 1, MidpointRounding.AwayFromZero);

    /// <summary>Weekly bars (active users) and line (average logs per active client).</summary>
    public object WeeklyChart => new
    {
        labels = Stats.Weeks.Select(w => w.WeekStart.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)),
        activeUsers = Stats.Weeks.Select(w => w.ActiveUsers),
        averageLogs = Stats.Weeks.Select(w => w.AverageLogsPerActiveClient)
    };

    /// <summary>Appointments per trainer bar chart.</summary>
    public object TrainerChart => new
    {
        labels = Stats.Trainers.Select(t => t.TrainerName),
        values = Stats.Trainers.Select(t => t.AppointmentCount)
    };
}
