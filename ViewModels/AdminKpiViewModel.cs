namespace HealthTrack.ViewModels;

/// <summary>Aggregate counts only (BR-08): never individual workout or meal rows.</summary>
public sealed record AdminKpiViewModel(
    int Clients,
    int Trainers,
    int Administrators,
    int ActiveUsers7Days,
    IReadOnlyList<StatusCount> AppointmentsByStatus,
    IReadOnlyList<string> DayLabels,
    IReadOnlyList<int> LogsPerDay,
    int WorkoutLogs,
    int MealLogs,
    int MeasurementLogs,
    IReadOnlyList<string> UnassignedClients,
    IReadOnlyList<ActivityEntry> RecentActivity)
{
    public int LogsThisWeek => LogsPerDay.Sum();
}

public sealed record StatusCount(string Status, int Count);

/// <summary>One audit row as the Administrator sees it: who, what, when (REQ-FUNC-4.6).</summary>
public sealed record ActivityEntry(string User, string Action, string When);
