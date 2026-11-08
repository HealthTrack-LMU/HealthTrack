using HealthTrack.ViewModels;

namespace HealthTrack.Services;

/// <summary>
/// Builds the dashboard view models from the report, audit and user services. It holds no business rules of its own
/// and no queries; the Client and Trainer dashboards will get their methods here in later stages.
/// </summary>
public sealed class DashboardService(ReportService reports, IAuditService audit, AdminUserService adminUsers)
{
    private const int ActivityCount = 50;

    /// <summary>
    /// The Administrator dashboard: live aggregate figures, the unassigned Clients and the latest 50 audit entries
    /// (REQ-FUNC-4.1, 4.2, 4.6). Null when the caller is not an Administrator. Counts and account names only (BR-08).
    /// </summary>
    public async Task<AdminKpiViewModel?> GetAdminAsync()
    {
        var overview = await reports.GetAdminOverviewAsync();
        if (overview is null)
        {
            return null;
        }

        // One after another: the services share the request's DbContext.
        var latest = await audit.GetLatestAsync(ActivityCount);
        var unassigned = await adminUsers.GetUnassignedClientsAsync();

        return new AdminKpiViewModel(
            overview.ActiveClients, overview.ActiveTrainers, overview.ActiveAdministrators, overview.DeactivatedUsers,
            overview.ActiveUsers7Days, overview.AppointmentsByStatus, overview.DayLabels, overview.LogsPerDay,
            overview.WorkoutLogs, overview.MealLogs, overview.MeasurementLogs,
            unassigned.Items.Select(c => new UnassignedClient(c.Id, c.FullName)).ToList(), unassigned.Total,
            latest.Select(e => new ActivityEntry(e.ActorName ?? e.ActorEmail ?? "Anonymous", e.Action, e.CreatedAt)).ToList());
    }
}
