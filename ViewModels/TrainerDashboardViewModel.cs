namespace HealthTrack.ViewModels;

/// <summary>What the Trainer dashboard shows (REQ-FUNC-3.1, 3.5, 3.6). Assigned Clients only (BR-03).</summary>
public sealed record TrainerDashboardViewModel(
    IReadOnlyList<AssignedClient> Clients,
    IReadOnlyList<PendingRequest> Requests);

/// <summary>Adherence = logged plan items / planned items over the last 7 days, as a percentage.</summary>
public sealed record AssignedClient(string Id, string Name, string Plan, decimal WeightKg, decimal Bmi, int Adherence, string LastLog);

public sealed record PendingRequest(string Name, string Day, string Month, string Time, string Kind);
