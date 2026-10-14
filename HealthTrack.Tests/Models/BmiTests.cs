using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using HealthTrack.Models;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Models;

/// <summary>BMI is computed, read-only and never stored (BR-06, Appendix C.2).</summary>
[TestClass]
public sealed class BmiTests
{
    // Reflection keeps this test compiling before the Bmi property exists, so it fails by assertion.
    private static PropertyInfo? BmiProperty => typeof(HealthMeasurement).GetProperty("Bmi");

    [TestMethod]
    public void Bmi_70kgAt175cm_Is22Point9()
    {
        var prop = BmiProperty;
        Assert.IsNotNull(prop, "HealthMeasurement.Bmi must exist.");

        Assert.AreEqual(22.9m, (decimal)prop.GetValue(ValidMeasurement())!);
    }

    [TestMethod]
    public void Bmi_RoundsMidpointAwayFromZero()
    {
        var prop = BmiProperty;
        Assert.IsNotNull(prop, "HealthMeasurement.Bmi must exist.");

        // 20.25 / (1.0)^2 = 20.25 exactly, a midpoint: AwayFromZero gives 20.3 (banker's rounding would give 20.2).
        var m = ValidMeasurement();
        m.WeightKg = 20.25m;
        m.HeightCm = 100m;

        Assert.AreEqual(20.3m, (decimal)prop.GetValue(m)!);
    }

    [TestMethod]
    public void Bmi_IsDecimalReadOnlyAndNotMapped()
    {
        var prop = BmiProperty;
        Assert.IsNotNull(prop, "HealthMeasurement.Bmi must exist.");

        Assert.AreEqual(typeof(decimal), prop.PropertyType);
        Assert.IsNull(prop.SetMethod, "Bmi must have no setter.");
        Assert.IsNotNull(prop.GetCustomAttribute<NotMappedAttribute>(), "Bmi must be [NotMapped].");
    }
}
