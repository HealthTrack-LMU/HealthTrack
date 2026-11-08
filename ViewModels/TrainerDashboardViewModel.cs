namespace HealthTrack.ViewModels;

/// <summary>
/// What the Trainer dashboard shows (REQ-FUNC-3.1, 3.5, 3.6): typed values, null meaning "no data". Assigned Clients only
/// (BR-03). Times are UTC; the view converts them. Deactivated Clients are rows but are left out of every figure (BR-09).
/// </summary>
public sealed record TrainerDashboardViewModel(
    DateOnly Today,
    IReadOnlyList<AssignedClient> Clients,
    int ActiveClients,
    int DeactivatedClients,
    int? AverageAdherence,
    AdherenceBreakdown Breakdown,
    IReadOnlyList<AssignedClient> NeedsAttention,
    int PendingCount,
    IReadOnlyList<PendingRequest> Requests);

/// <summary>
/// One assigned Client row. Adherence is the logged share of planned items over the last 7 days (Appendix C.3);
/// null means "No plan". A deactivated Client has no adherence.
/// </summary>
public sealed record AssignedClient(
    string Id,
    string Name,
    bool IsActive,
    string? PlanTitle,
    decimal? WeightKg,
    decimal? Bmi,
    string? BmiCategory,
    DateOnly? LastActivity,
    int? Adherence,
    string AdherenceDisplay,
    AdherenceLevel Level);

/// <summary>How many active Clients are at each adherence level; NoPlan Clients are counted apart, never as at risk.</summary>
public sealed record AdherenceBreakdown(int OnTrack, int NeedsNudge, int AtRisk, int NoPlan);

/// <summary>A Pending appointment request addressed to the Trainer: no reason text (it stays encrypted).</summary>
public sealed record PendingRequest(int Id, string ClientName, DateTime StartUtc, int Minutes);

/// <summary>Adherence levels. NoPlan is neutral and is not a bad result.</summary>
public enum AdherenceLevel { NoPlan, AtRisk, NeedsNudge, OnTrack }

/// <summary>The adherence thresholds, defined once (the prototype's values) for the service and the view.</summary>
public static class AdherenceLevels
{
    public const int OnTrackFrom = 80;
    public const int NeedsNudgeFrom = 50;

    /// <summary>"Needs attention" lists active Clients with an adherence below this.</summary>
    public const int AttentionBelow = 60;

    public static AdherenceLevel For(int? percentage) => percentage switch
    {
        null => AdherenceLevel.NoPlan,
        >= OnTrackFrom => AdherenceLevel.OnTrack,
        >= NeedsNudgeFrom => AdherenceLevel.NeedsNudge,
        _ => AdherenceLevel.AtRisk
    };

    public static string Label(AdherenceLevel level) => level switch
    {
        AdherenceLevel.OnTrack => "On track",
        AdherenceLevel.NeedsNudge => "Needs a nudge",
        AdherenceLevel.AtRisk => "At risk",
        _ => "No plan"
    };

    /// <summary>The row colour class suffix used by the Trainer table (lvl-high, lvl-mid, lvl-low or lvl-none).</summary>
    public static string Css(AdherenceLevel level) => level switch
    {
        AdherenceLevel.OnTrack => "high",
        AdherenceLevel.NeedsNudge => "mid",
        AdherenceLevel.AtRisk => "low",
        _ => "none"
    };
}
