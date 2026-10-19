using Microsoft.VisualStudio.TestTools.UnitTesting;
using HealthTrack.Services;

[TestClass]
public class ProgressServiceTests
{
    private readonly ProgressService _progressService = new ProgressService();

    [TestMethod]
    public void CalculateBmi_ValidWeightAndHeight_ReturnsExpectedBmi()
    {
        // Arrange (Given a Client logs weight 70 kg and height 175 cm)
        decimal weightKg = 70m;
        decimal heightCm = 175m;

        // Act
        decimal bmi = _progressService.CalculateBmi(weightKg, heightCm);

        // Assert (Then BMI is 22.9)
        Assert.AreEqual(22.9m, bmi);
    }

    [TestMethod]
    [DataRow(50.0, 170, 17.3, "Underweight")]
    [DataRow(70.0, 175, 22.9, "Normal")]
    [DataRow(80.0, 170, 27.7, "Overweight")]
    [DataRow(95.0, 165, 34.9, "Obese")]
    public void GetBmiCategory_BoundaryValues_ReturnsCorrectCategory(double weight, double height, double expectedBmi, string expectedCategory)
    {
        decimal bmi = _progressService.CalculateBmi((decimal)weight, (decimal)height);
        string category = _progressService.GetBmiCategory(bmi);

        Assert.AreEqual((decimal)expectedBmi, bmi);
        Assert.AreEqual(expectedCategory, category);
    }
}