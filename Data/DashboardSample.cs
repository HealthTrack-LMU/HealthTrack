using System.Text.Json;
using HealthTrack.ViewModels;

namespace HealthTrack.Data;

/// <summary>Sample figures for the Client and Trainer dashboards, read once from Data/dashboard-sample.json. The Administrator dashboard is live (DashboardService).</summary>
// ponytail: sample data until stages 3 to 5 replace each section with real queries.
public sealed record DashboardSample(ClientDashboardViewModel Client, TrainerDashboardViewModel Trainer)
{
    public static DashboardSample Load(string contentRoot)
    {
        var path = Path.Combine(contentRoot, "Data", "dashboard-sample.json");
        var sample = JsonSerializer.Deserialize<DashboardSample>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return sample is { Client: not null, Trainer: not null }
            ? sample
            : throw new InvalidOperationException($"{path} must have client and trainer sections.");
    }
}
