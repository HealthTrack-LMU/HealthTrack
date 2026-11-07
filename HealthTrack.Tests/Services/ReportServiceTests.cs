using HealthTrack.Services;

namespace HealthTrack.Tests.Services;

/// <summary>Pure parts of ReportService: CSV generators and display text. The queries are covered by ReportServiceQueryTests.</summary>
[TestClass]
public class ReportServiceTests
{
    private static ClientPerformanceDto Client(string name, decimal? change = -1.0m, int? adherence = 80) => new()
    {
        ClientName = name,
        AdherencePercentage = adherence,
        AdherenceDisplay = adherence is null ? "No plan" : $"{adherence}%",
        WeightChangeKg = change,
        WorkoutsCount = 5,
        CaloriesBurned = 1500
    };

    // S1: Gherkin "CSV export": header plus one record per client.
    [TestMethod]
    public void ExportClientPerformanceCsv_ThreeRows_ReturnsHeaderAndThreeDataRecords()
    {
        var csv = CsvTestParser.Parse(ReportService.GenerateClientPerformanceCsv([Client("Client A"), Client("Client B"), Client("Client C", null, null)]));

        Assert.HasCount(4, csv);
        CollectionAssert.AreEqual(new[] { "Client", "Account", "Adherence (%)", "Weight change (kg)", "Workouts", "Calories burned" }, csv[0]);
        CollectionAssert.AreEqual(new[] { "Client A", "Active", "80", "-1.0", "5", "1500" }, csv[1]);
        CollectionAssert.AreEqual(new[] { "Client C", "Active", "No plan", "n/a", "5", "1500" }, csv[3]);
    }

    [TestMethod]
    public void ExportClientPerformanceCsv_DeactivatedClient_IsMarked()
    {
        var csv = CsvTestParser.Parse(ReportService.GenerateClientPerformanceCsv([new ClientPerformanceDto { ClientName = "Old", IsActive = false }]));

        Assert.AreEqual("Deactivated", csv[1][1]);
    }

    // S2: special characters round-trip; formula starts are neutralised in text only; numbers stay numbers.
    [TestMethod]
    public void ExportClientPerformanceCsv_SpecialNames_RoundTripAndFormulaStartsAreGuarded()
    {
        string[] names = ["Smith, \"Jo\"", "Line\nBreak", "Zoë Ünïcode", "=SUM(1+1)", "+1", "-x", "@cmd", " padded "];

        var csv = CsvTestParser.Parse(ReportService.GenerateClientPerformanceCsv(names.Select(n => Client(n)).ToList()));

        CollectionAssert.AreEqual(new[] { "Smith, \"Jo\"", "Line\nBreak", "Zoë Ünïcode", "'=SUM(1+1)", "'+1", "'-x", "'@cmd", " padded " }, csv.Skip(1).Select(r => r[0]).ToArray());
        Assert.IsTrue(csv.Skip(1).All(r => r[3] == "-1.0"), "The numeric weight change must not get a guard prefix.");
    }

    // S3
    [TestMethod]
    public void Csv_StartsWithUtf8BomAndUsesCrLf()
    {
        var bytes = ReportService.GenerateClientPerformanceCsv([Client("A")]);

        CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("\n", text.Replace("\r\n", ""), "Every line break must be CRLF.");
        Assert.EndsWith("\r\n", text);
    }

    [TestMethod]
    public void EmptyReports_StillHaveAHeaderRow()
    {
        Assert.HasCount(1, CsvTestParser.Parse(ReportService.GenerateClientPerformanceCsv([])));
        Assert.HasCount(1, CsvTestParser.Parse(ReportService.GeneratePopularRoutinesCsv(new PopularRoutinesReportDto())));
        Assert.HasCount(1, CsvTestParser.Parse(ReportService.GenerateEngagementCsv(new EngagementStatsDto())));
    }

    // S4
    [TestMethod]
    public void PopularRoutinesCsv_ListsExercisesThenPlanTypes()
    {
        var report = new PopularRoutinesReportDto
        {
            Exercises = [new PopularRoutineDto { ExerciseName = "Squat", Count = 5 }, new PopularRoutineDto { ExerciseName = "Lunge", Count = 2 }],
            PlanTypes = [new PlanTypeCountDto { PlanType = "Workout", Count = 3 }]
        };

        var csv = CsvTestParser.Parse(ReportService.GeneratePopularRoutinesCsv(report));

        Assert.HasCount(4, csv);
        CollectionAssert.AreEqual(new[] { "Section", "Name", "Count" }, csv[0]);
        CollectionAssert.AreEqual(new[] { "Exercise", "Squat", "5" }, csv[1]);
        CollectionAssert.AreEqual(new[] { "Exercise", "Lunge", "2" }, csv[2]);
        CollectionAssert.AreEqual(new[] { "Plan type", "Workout", "3" }, csv[3]);
    }

    [TestMethod]
    public void EngagementCsv_ListsWeeksThenTrainers_AndOnlyTrainerNames()
    {
        var stats = new EngagementStatsDto
        {
            Weeks = [new WeeklyEngagementDto { WeekStart = new DateOnly(2026, 11, 2), ActiveUsers = 4, ActiveClients = 3, AverageLogsPerActiveClient = 2.5m }],
            Trainers = [new TrainerAppointmentCountDto { TrainerName = "Tessa Trainer", AppointmentCount = 7 }]
        };

        var bytes = ReportService.GenerateEngagementCsv(stats);
        var csv = CsvTestParser.Parse(bytes);

        Assert.HasCount(3, csv);
        CollectionAssert.AreEqual(new[] { "Section", "Label", "Active users", "Active clients", "Avg logs per active client", "Appointments" }, csv[0]);
        CollectionAssert.AreEqual(new[] { "Week", "2026-11-02", "4", "3", "2.5", "" }, csv[1]);
        CollectionAssert.AreEqual(new[] { "Trainer", "Tessa Trainer", "", "", "", "7" }, csv[2]);
        Assert.DoesNotContain("Alice Anderson", System.Text.Encoding.UTF8.GetString(bytes));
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
