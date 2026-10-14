using HealthTrack.Models;

namespace HealthTrack.Tests.Models;

/// <summary>Enum values and encryption naming rules from the SRS (Appendix B, REQ-NF-SEC-3.3).</summary>
[TestClass]
public sealed class SchemaConventionTests
{
    private static readonly Type[] Entities =
    [
        typeof(ApplicationUser), typeof(WorkoutPlan), typeof(WorkoutPlanItem), typeof(DietPlan),
        typeof(DietPlanItem), typeof(WorkoutLog), typeof(MealLog), typeof(HealthMeasurement),
        typeof(Appointment), typeof(Notification), typeof(Feedback), typeof(AuditLog)
    ];

    // 7. Enum names, order and numeric values.
    private static void AssertEnum<TEnum>(params string[] expectedNames) where TEnum : struct, Enum
    {
        Assert.AreEqual(typeof(byte), Enum.GetUnderlyingType(typeof(TEnum)));
        CollectionAssert.AreEqual(expectedNames, Enum.GetNames<TEnum>());
        for (var i = 0; i < expectedNames.Length; i++)
        {
            Assert.AreEqual((byte)i, Convert.ToByte(Enum.Parse<TEnum>(expectedNames[i])));
        }
    }

    [TestMethod]
    public void AppointmentStatus_MatchesSrs() =>
        AssertEnum<AppointmentStatus>("Pending", "Approved", "Rejected", "Cancelled", "Completed");

    [TestMethod]
    public void MealType_MatchesSrs() =>
        AssertEnum<MealType>("Breakfast", "Lunch", "Dinner", "Snack");

    [TestMethod]
    public void NotificationType_MatchesSrs() =>
        AssertEnum<NotificationType>("WorkoutReminder", "MealReminder", "AppointmentReminder", "Alert");

    // 8. Sensitive fields exist only as ciphertext *Enc properties.
    [TestMethod]
    public void NoEntityHasPlaintextSensitiveProperty()
    {
        string[] forbidden = ["BloodPressure", "HeartRate", "Notes", "Reason", "Message"];

        foreach (var entity in Entities)
        {
            foreach (var name in forbidden)
            {
                // Appendix B defines two plain columns with these names that REQ-NF-SEC-3.3 does not encrypt:
                // WorkoutPlanItem.Notes (B.2, trainer-authored plan text) and Notification.Message (B.5,
                // short alert text). The encrypted counterparts are WorkoutLog.NotesEnc and Feedback.MessageEnc.
                if ((entity == typeof(WorkoutPlanItem) && name == "Notes")
                    || (entity == typeof(Notification) && name == "Message"))
                {
                    continue;
                }

                Assert.IsNull(entity.GetProperty(name), $"{entity.Name} must not have a plaintext '{name}' property.");
            }
        }
    }

    [TestMethod]
    [DataRow(typeof(WorkoutLog), "NotesEnc")]
    [DataRow(typeof(HealthMeasurement), "BloodPressureEnc")]
    [DataRow(typeof(HealthMeasurement), "HeartRateEnc")]
    [DataRow(typeof(Appointment), "ReasonEnc")]
    [DataRow(typeof(Feedback), "MessageEnc")]
    public void EncryptedProperty_ExistsAsString(Type entity, string name)
    {
        var prop = entity.GetProperty(name);

        Assert.IsNotNull(prop, $"{entity.Name}.{name} must exist.");
        Assert.AreEqual(typeof(string), prop.PropertyType);
    }
}
