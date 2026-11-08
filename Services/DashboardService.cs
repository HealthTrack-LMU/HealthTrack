using HealthTrack.ViewModels;

namespace HealthTrack.Services;

/// <summary>
/// Builds the dashboard view models from the report, audit and user services. It holds no business rules of its own
/// and no queries; the Trainer dashboard will get its method here in a later stage.
/// </summary>
public sealed class DashboardService(
    ReportService reports,
    IAuditService audit,
    AdminUserService adminUsers,
    IAccessScopeService scope,
    TimeProvider time,
    ProgressService progress,
    PlanService plans,
    AppointmentService appointments,
    NotificationService notifications,
    FeedbackService feedback)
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

    /// <summary>
    /// The Trainer dashboard (REQ-FUNC-3.1, 3.5, 3.6). The Trainer is always the signed-in principal (BR-03); null for anyone
    /// else. Deactivated Clients stay in the table but are left out of the active count, the average, the breakdown and the
    /// attention list (BR-09). "No plan" has no percentage, so it is never "at risk" and never in the average.
    /// </summary>
    public async Task<TrainerDashboardViewModel?> GetTrainerAsync()
    {
        if (!scope.IsTrainer || scope.UserId is not { } trainerId)
        {
            return null;
        }

        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var summaries = await progress.GetAssignedClientSummariesAsync(trainerId, today);
        var pending = await appointments.GetPendingRequestsAsync(trainerId, time.GetUtcNow().UtcDateTime);

        var rows = summaries.Select(s =>
        {
            var percentage = s.IsActive ? s.Adherence?.Percentage : null;
            var display = !s.IsActive ? "—" : s.Adherence?.Display ?? "No plan";
            return new AssignedClient(s.Id, s.Name, s.IsActive, s.PlanTitle, s.WeightKg, s.Bmi, s.BmiCategory, s.LastActivity,
                percentage, display, AdherenceLevels.For(percentage));
        }).ToList();

        var active = rows.Where(r => r.IsActive).ToList();
        var measured = active.Where(r => r.Adherence is not null).Select(r => r.Adherence!.Value).ToList();
        int? average = measured.Count == 0 ? null : (int)Math.Round(measured.Average(), MidpointRounding.AwayFromZero);
        var breakdown = new AdherenceBreakdown(
            active.Count(r => r.Level == AdherenceLevel.OnTrack), active.Count(r => r.Level == AdherenceLevel.NeedsNudge),
            active.Count(r => r.Level == AdherenceLevel.AtRisk), active.Count(r => r.Level == AdherenceLevel.NoPlan));
        var attention = active.Where(r => r.Adherence < AdherenceLevels.AttentionBelow)
            .OrderBy(r => r.Adherence).ThenBy(r => r.Name).ToList();

        return new TrainerDashboardViewModel(
            today, rows, active.Count, rows.Count - active.Count, average, breakdown, attention, pending.Total, pending.Items);
    }

    /// <summary>
    /// The Client dashboard (REQ-FUNC-2.1 to 2.5). The Client is always the signed-in principal, never a request value
    /// (BR-02); null for anyone who is not a Client. Each service runs its few narrow queries one after another on the
    /// request's DbContext, and today comes from the clock's local date.
    /// </summary>
    public async Task<ClientDashboardViewModel?> GetClientAsync()
    {
        if (!scope.IsClient || scope.UserId is not { } clientId)
        {
            return null;
        }

        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var nowUtc = time.GetUtcNow().UtcDateTime;

        var tiles = await progress.GetDashboardTilesAsync(clientId);
        var plan = await plans.GetTodaysPlanAsync(clientId, today);
        var upcoming = await appointments.GetNextAppointmentsAsync(clientId, nowUtc);
        var unread = await notifications.UnreadCountAsync(clientId);
        var recent = await notifications.GetRecentAsync(clientId);
        var latestFeedback = await feedback.GetLatestForClientAsync(clientId);

        return new ClientDashboardViewModel(
            today, tiles.Current?.WeightKg, tiles.Current?.MeasuredOn, tiles.Current?.Bmi, tiles.Current?.Category,
            tiles.WeightChange30Days, tiles.CaloriesBurned7Days, tiles.CaloriesToday, tiles.CalorieTarget,
            plan, upcoming, unread, recent, latestFeedback);
    }
}
