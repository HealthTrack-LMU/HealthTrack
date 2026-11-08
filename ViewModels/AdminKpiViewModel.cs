namespace HealthTrack.ViewModels;

/// <summary>Aggregate counts only (BR-08): never individual workout or meal rows.</summary>
public sealed record AdminKpiViewModel(
    int Clients,
    int Trainers,
    int Administrators,
    int DeactivatedUsers,
    int ActiveUsers7Days,
    IReadOnlyList<StatusCount> AppointmentsByStatus,
    IReadOnlyList<string> DayLabels,
    IReadOnlyList<int> LogsPerDay,
    int WorkoutLogs,
    int MealLogs,
    int MeasurementLogs,
    IReadOnlyList<UnassignedClient> UnassignedClients,
    int UnassignedTotal,
    IReadOnlyList<ActivityEntry> RecentActivity)
{
    public int LogsThisWeek => LogsPerDay.Sum();
}

public sealed record StatusCount(string Status, int Count);

/// <summary>A Client without a trainer, for the dashboard panel.</summary>
public sealed record UnassignedClient(string Id, string Name);

/// <summary>One audit row as the Administrator sees it: who, what, when in UTC (the view shows local time). The detail text is never included (REQ-FUNC-4.6).</summary>
public sealed record ActivityEntry(string User, string Action, DateTime WhenUtc);

/// <summary>Readable labels for audit action names; an unknown action shows its raw name.</summary>
public static class ActivityLabels
{
    private static readonly Dictionary<string, string> Map = new()
    {
        ["Login"] = "Signed in",
        ["LoginFailed"] = "Failed sign-in attempt",
        ["LoginLockedOut"] = "Account locked out",
        ["Logout"] = "Signed out",
        ["Register"] = "Registered an account",
        ["ChangePassword"] = "Changed password",
        ["ChangePasswordFailed"] = "Password change failed",
        ["ReminderSettingsChanged"] = "Changed reminder settings",
        ["AdminCreateUser"] = "Created a staff account",
        ["AdminDeactivateUser"] = "Deactivated an account",
        ["AdminReactivateUser"] = "Reactivated an account",
        ["AdminAssignTrainer"] = "Assigned a trainer",
        ["AdminReassignTrainer"] = "Reassigned a trainer",
        ["AdminUnassignTrainer"] = "Removed a trainer",
        ["TrainerViewedClient"] = "Trainer viewed a client"
    };

    /// <summary>The label for an action, or the action itself when there is none.</summary>
    public static string For(string action) => Map.GetValueOrDefault(action, action);
}
