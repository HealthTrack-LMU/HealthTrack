using HealthTrack.Models;
using HealthTrack.Services;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Services;

/// <summary>Pure BMI, category and adherence-text rules (BR-06, REQ-FUNC-7.2, Appendix C.2/C.3). No database needed.</summary>
[TestClass]
public sealed class ProgressServiceTests
{
    // The BMI methods never touch the context or the clock, so a service built without a database is enough here.
    private static ProgressService NewService() => new(null!, TimeProvider.System);

    [TestMethod]
    public void CalculateBmi_70kgAt175cm_Is22Point9AndNormal()
    {
        var bmi = NewService().CalculateBmi(70m, 175m);

        Assert.AreEqual(22.9m, bmi);
        Assert.AreEqual("Normal", NewService().GetBmiCategory(bmi));
    }

    [TestMethod]
    public void CalculateBmi_MidpointRoundsAwayFromZero()
    {
        // 20.25 kg at 100 cm is exactly 20.25: away from zero gives 20.3 (banker's rounding would give 20.2).
        Assert.AreEqual(20.3m, HealthMeasurement.CalculateBmi(20.25m, 100m));
        Assert.AreEqual(20.3m, NewService().CalculateBmi(20.25m, 100m));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-5)]
    public void CalculateBmi_HeightNotPositive_ReturnsZero(int heightCm)
    {
        Assert.AreEqual(0m, HealthMeasurement.CalculateBmi(70m, heightCm));
        Assert.AreEqual(0m, NewService().CalculateBmi(70m, heightCm));
    }

    [TestMethod]
    [DataRow(18.4, "Underweight")]
    [DataRow(18.5, "Normal")]
    [DataRow(24.9, "Normal")]
    [DataRow(25.0, "Overweight")]
    [DataRow(29.9, "Overweight")]
    [DataRow(30.0, "Obese")]
    public void GetBmiCategory_Boundaries_ReturnExpectedCategory(double bmi, string expected)
    {
        Assert.AreEqual(expected, NewService().GetBmiCategory((decimal)bmi));
    }

    [TestMethod]
    [DataRow(70.0, 175.0)]
    [DataRow(50.0, 170.0)]
    [DataRow(95.0, 165.0)]
    public void MeasurementBmi_EqualsServiceCalculateBmi(double weight, double height)
    {
        var measurement = ValidMeasurement();
        measurement.WeightKg = (decimal)weight;
        measurement.HeightCm = (decimal)height;

        Assert.AreEqual(NewService().CalculateBmi(measurement.WeightKg, measurement.HeightCm), measurement.Bmi);
        Assert.AreEqual(HealthMeasurement.CalculateBmi(measurement.WeightKg, measurement.HeightCm), measurement.Bmi);
    }

    [TestMethod]
    [DataRow(4, 3, "75%")]
    [DataRow(8, 1, "13%")] // 12.5 rounds away from zero
    [DataRow(4, 6, "100%")] // clamped
    [DataRow(0, 3, "No plan")]
    public void CalculateAdherenceString_RoundsClampsAndHandlesNoPlan(int scheduled, int logged, string expected)
    {
        Assert.AreEqual(expected, NewService().CalculateAdherenceString(scheduled, logged));
    }
}
