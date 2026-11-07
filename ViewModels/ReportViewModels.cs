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
}

/// <summary>Most popular routines and plan types (REQ-FUNC-7.5).</summary>
public class RoutinesReportViewModel
{
    public required ReportPeriod Period { get; init; }
    public PopularRoutinesReportDto Report { get; init; } = new();
    public string? Error { get; init; }
}

/// <summary>System engagement for Administrators (REQ-FUNC-7.6).</summary>
public class EngagementReportViewModel
{
    public required ReportPeriod Period { get; init; }
    public EngagementStatsDto Stats { get; init; } = new();
    public string? Error { get; init; }
}
