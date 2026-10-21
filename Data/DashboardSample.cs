using System.Text.Json;
using HealthTrack.ViewModels;

namespace HealthTrack.Data;

/// <summary>Sample figures for the three dashboards, read once from Data/dashboard-sample.json.</summary>
// ponytail: sample data until Components 5 to 8 exist; replace each section with real queries per dashboard.
public sealed record DashboardSample(ClientDashboardViewModel Client, TrainerDashboardViewModel Trainer, AdminKpiViewModel Admin)
{
    public static DashboardSample Load(string contentRoot)
    {
        var path = Path.Combine(contentRoot, "Data", "dashboard-sample.json");
        var sample = JsonSerializer.Deserialize<DashboardSample>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return sample is { Client: not null, Trainer: not null, Admin: not null }
            ? sample
            : throw new InvalidOperationException($"{path} must have client, trainer and admin sections.");
    }
}
