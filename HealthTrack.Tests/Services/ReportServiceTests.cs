using HealthTrack.Services;

namespace HealthTrack.Tests.Services;

/// <summary>Pure parts of ReportService; the queries are covered by ReportServiceQueryTests.</summary>
[TestClass]
public class ReportServiceTests
{
    [TestMethod]
    public void ExportClientPerformanceCsv_ThreeRows_ReturnsHeaderAndThreeDataRows()
    {
        var data = new List<ClientPerformanceDto>
        {
            new() { ClientName = "Client A", AdherencePercentage = 80, AdherenceDisplay = "80%", WeightChangeKg = -1.0m, WorkoutsCount = 5, CaloriesBurned = 1500 },
            new() { ClientName = "Client B", AdherencePercentage = 90, AdherenceDisplay = "90%", WeightChangeKg = -0.5m, WorkoutsCount = 6, CaloriesBurned = 1800 },
            new() { ClientName = "Client C", AdherenceDisplay = "No plan", WeightChangeKg = null, WorkoutsCount = 3, CaloriesBurned = 900 }
        };

        var csvBytes = ReportService.GenerateClientPerformanceCsv(data);
        var csvString = System.Text.Encoding.UTF8.GetString(csvBytes);
        var lines = csvString.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);

        Assert.HasCount(4, lines);
        Assert.Contains("Client", lines[0]);
        Assert.Contains("-1.0 kg", lines[1]);
        Assert.Contains("n/a", lines[3]);
    }

    [TestMethod]
    [DataRow(0.8, "+0.8 kg")]
    [DataRow(-1.2, "-1.2 kg")]
    [DataRow(0.0, "0.0 kg")]
    public void WeightChangeDisplay_FormatsSignedKilograms(double change, string expected)
    {
        Assert.AreEqual(expected, new ClientPerformanceDto { WeightChangeKg = (decimal)change }.WeightChangeDisplay);
    }

    [TestMethod]
    public void WeightChangeDisplay_NoChangeValue_IsNotAvailable()
    {
        Assert.AreEqual("n/a", new ClientPerformanceDto { WeightChangeKg = null }.WeightChangeDisplay);
    }
}
