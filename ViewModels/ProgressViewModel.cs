using HealthTrack.Services;

namespace HealthTrack.ViewModels;

/// <summary>Data for the Client progress page: the latest BMI reading (null before any measurement) and the first chart range.</summary>
public class ProgressViewModel
{
    public CurrentBmiDto? Current { get; set; }

    /// <summary>Days shown by the weight chart when the page opens.</summary>
    public int DefaultRange { get; set; } = 30;
}
