using System.Text.Json;
using HealthTrack.ViewModels;

namespace HealthTrack.Data;

/// <summary>Sample figures for the Trainer dashboard, read once from Data/dashboard-sample.json. The Administrator and Client dashboards are live (DashboardService).</summary>
// ponytail: sample data until stages 4 and 5 replace the Trainer section with real queries.
public sealed record DashboardSample(TrainerDashboardViewModel Trainer)
{
    public static DashboardSample Load(string contentRoot)
    {
        var path = Path.Combine(contentRoot, "Data", "dashboard-sample.json");
        var sample = JsonSerializer.Deserialize<DashboardSample>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return sample is { Trainer: not null }
            ? sample
            : throw new InvalidOperationException($"{path} must have a trainer section.");
    }
}
