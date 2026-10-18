namespace HealthTrack.ViewModels;

/// <summary>Aggregate counts only (BR-08): never individual workout or meal rows.</summary>
public sealed record AdminKpiViewModel(
    int Clients,
    int Trainers,
    int Administrators,
    int ActiveUsers7Days,
    IReadOnlyList<(string Status, int Count)> AppointmentsByStatus,
    IReadOnlyList<int> LogsPerDay)
{
    public int LogsThisWeek => LogsPerDay.Sum();

    // ponytail: UI-only phase, fixed placeholder numbers. Replace with ReportService database aggregates (REQ-FUNC-4.1/4.2).
    public static AdminKpiViewModel Placeholder() => new(
        Clients: 5, Trainers: 2, Administrators: 1, ActiveUsers7Days: 6,
        AppointmentsByStatus: [("Pending", 3), ("Approved", 4), ("Rejected", 1), ("Cancelled", 2), ("Completed", 9)],
        LogsPerDay: [4, 7, 5, 9, 6, 12, 5]);
}
