using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace HealthTrack.Tests.Data;

/// <summary>
/// Inspects the EF model (tables, indexes, delete behavior, column types, defaults) without opening a connection.
/// The connection string is a dummy; nothing is ever sent to a server.
/// </summary>
[TestClass]
public sealed class ModelMetadataTests
{
    private static readonly Lazy<IModel> DesignModel = new(() =>
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=(localdb)\\DoesNotExist;Database=Dummy;Trusted_Connection=True")
            .Options;
        using var context = new ApplicationDbContext(options);
        return context.GetService<IDesignTimeModel>().Model;
    });

    private static IEntityType Entity(Type type) =>
        DesignModel.Value.FindEntityType(type) ?? throw new AssertFailedException($"{type.Name} is not in the model.");

    private static IProperty Prop(Type type, string name) =>
        Entity(type).FindProperty(name) ?? throw new AssertFailedException($"{type.Name}.{name} is not mapped.");

    // Table names (Appendix B). The Feedback table is singular while the DbSet is Feedbacks.
    [TestMethod]
    [DataRow(typeof(ApplicationUser), "AspNetUsers")]
    [DataRow(typeof(WorkoutPlan), "WorkoutPlans")]
    [DataRow(typeof(WorkoutPlanItem), "WorkoutPlanItems")]
    [DataRow(typeof(DietPlan), "DietPlans")]
    [DataRow(typeof(DietPlanItem), "DietPlanItems")]
    [DataRow(typeof(WorkoutLog), "WorkoutLogs")]
    [DataRow(typeof(MealLog), "MealLogs")]
    [DataRow(typeof(HealthMeasurement), "HealthMeasurements")]
    [DataRow(typeof(Appointment), "Appointments")]
    [DataRow(typeof(Notification), "Notifications")]
    [DataRow(typeof(Feedback), "Feedback")]
    [DataRow(typeof(AuditLog), "AuditLogs")]
    public void TableName_MatchesAppendixB(Type entity, string table) =>
        Assert.AreEqual(table, Entity(entity).GetTableName());

    // Indexes: entity, expected database name, columns in order.
    [TestMethod]
    [DataRow(typeof(ApplicationUser), "IX_AspNetUsers_TrainerId", "TrainerId")]
    [DataRow(typeof(WorkoutPlan), "IX_WorkoutPlans_TrainerId", "TrainerId")]
    [DataRow(typeof(WorkoutPlan), "IX_WorkoutPlans_ClientId", "ClientId")]
    [DataRow(typeof(DietPlan), "IX_DietPlans_TrainerId", "TrainerId")]
    [DataRow(typeof(DietPlan), "IX_DietPlans_ClientId", "ClientId")]
    [DataRow(typeof(WorkoutLog), "IX_WorkoutLogs_ClientId_LogDate", "ClientId,LogDate")]
    [DataRow(typeof(MealLog), "IX_MealLogs_ClientId_LogDate", "ClientId,LogDate")]
    [DataRow(typeof(HealthMeasurement), "IX_HealthMeasurements_ClientId_MeasuredOn", "ClientId,MeasuredOn")]
    [DataRow(typeof(Appointment), "IX_Appointments_ProviderId_StartUtc_EndUtc", "ProviderId,StartUtc,EndUtc")]
    [DataRow(typeof(Appointment), "IX_Appointments_ClientId_StartUtc", "ClientId,StartUtc")]
    [DataRow(typeof(Notification), "IX_Notifications_UserId_IsRead", "UserId,IsRead")]
    [DataRow(typeof(Notification), "IX_Notifications_UserId_ReminderKey", "UserId,ReminderKey")]
    public void Index_ExistsWithExpectedColumnsAndName(Type entity, string name, string columns)
    {
        var expected = columns.Split(',');
        var index = Entity(entity).GetIndexes()
            .SingleOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(expected));

        Assert.IsNotNull(index, $"{entity.Name} has no index on ({columns}).");
        Assert.AreEqual(name, index.GetDatabaseName());
    }

    [TestMethod]
    public void NotificationReminderKeyIndex_IsUniqueAndFilteredToNonNull()
    {
        var index = Entity(typeof(Notification)).GetIndexes()
            .Single(i => i.Properties.Select(p => p.Name).SequenceEqual(["UserId", "ReminderKey"]));

        Assert.IsTrue(index.IsUnique, "The (UserId, ReminderKey) index must be unique.");
        Assert.AreEqual("[ReminderKey] IS NOT NULL", index.GetFilter());
    }

    [TestMethod]
    public void NotificationUserIdIsReadIndex_IsNotUnique()
    {
        var index = Entity(typeof(Notification)).GetIndexes()
            .Single(i => i.Properties.Select(p => p.Name).SequenceEqual(["UserId", "IsRead"]));

        Assert.IsFalse(index.IsUnique);
    }

    // Delete behavior of each FK: entity, FK property, behavior, required.
    [TestMethod]
    [DataRow(typeof(ApplicationUser), "TrainerId", DeleteBehavior.Restrict, false)]
    [DataRow(typeof(WorkoutPlan), "TrainerId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(WorkoutPlan), "ClientId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(WorkoutPlanItem), "WorkoutPlanId", DeleteBehavior.Cascade, true)]
    [DataRow(typeof(DietPlan), "TrainerId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(DietPlan), "ClientId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(DietPlanItem), "DietPlanId", DeleteBehavior.Cascade, true)]
    [DataRow(typeof(WorkoutLog), "ClientId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(WorkoutLog), "WorkoutPlanItemId", DeleteBehavior.SetNull, false)]
    [DataRow(typeof(MealLog), "ClientId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(MealLog), "DietPlanItemId", DeleteBehavior.SetNull, false)]
    [DataRow(typeof(HealthMeasurement), "ClientId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(Appointment), "ClientId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(Appointment), "ProviderId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(Notification), "UserId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(Feedback), "TrainerId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(Feedback), "ClientId", DeleteBehavior.Restrict, true)]
    [DataRow(typeof(AuditLog), "UserId", DeleteBehavior.Restrict, false)]
    public void ForeignKey_HasExpectedDeleteBehavior(Type entity, string fkProperty, DeleteBehavior behavior, bool required)
    {
        var fk = Entity(entity).GetForeignKeys()
            .SingleOrDefault(f => f.Properties.Count == 1 && f.Properties[0].Name == fkProperty);

        Assert.IsNotNull(fk, $"{entity.Name}.{fkProperty} is not a foreign key.");
        Assert.AreEqual(behavior, fk.DeleteBehavior);
        Assert.AreEqual(required, fk.IsRequired);
    }

    [TestMethod]
    public void NoForeignKeyToUsers_Cascades()
    {
        var cascading = DesignModel.Value.GetEntityTypes()
            .SelectMany(e => e.GetForeignKeys())
            .Where(f => f.PrincipalEntityType.ClrType == typeof(ApplicationUser))
            // Identity's own claim/login/role/token tables cascade from users by design; only our entities are checked.
            .Where(f => f.DeclaringEntityType.ClrType.Namespace == typeof(ApplicationUser).Namespace)
            .Where(f => f.DeleteBehavior is DeleteBehavior.Cascade or DeleteBehavior.ClientCascade)
            .Select(f => $"{f.DeclaringEntityType.ClrType.Name}.{f.Properties[0].Name}")
            .ToList();

        Assert.IsEmpty(cascading, "FKs to AspNetUsers must not cascade (BR-09): " + string.Join(", ", cascading));
    }

    // Column types.
    [TestMethod]
    [DataRow(typeof(WorkoutPlanItem), "DayOfWeek", "tinyint")]
    [DataRow(typeof(DietPlanItem), "MealType", "tinyint")]
    [DataRow(typeof(MealLog), "MealType", "tinyint")]
    [DataRow(typeof(Appointment), "Status", "tinyint")]
    [DataRow(typeof(Notification), "Type", "tinyint")]
    [DataRow(typeof(ApplicationUser), "DateOfBirth", "date")]
    [DataRow(typeof(WorkoutPlan), "StartDate", "date")]
    [DataRow(typeof(WorkoutPlan), "EndDate", "date")]
    [DataRow(typeof(DietPlan), "StartDate", "date")]
    [DataRow(typeof(DietPlan), "EndDate", "date")]
    [DataRow(typeof(WorkoutLog), "LogDate", "date")]
    [DataRow(typeof(MealLog), "LogDate", "date")]
    [DataRow(typeof(HealthMeasurement), "MeasuredOn", "date")]
    [DataRow(typeof(Appointment), "StartUtc", "datetime2")]
    [DataRow(typeof(Appointment), "EndUtc", "datetime2")]
    [DataRow(typeof(Notification), "CreatedAt", "datetime2")]
    [DataRow(typeof(ApplicationUser), "LastLoginAt", "datetime2")]
    public void ColumnType_MatchesAppendixB(Type entity, string property, string columnType)
    {
        var actual = Prop(entity, property).GetColumnType();

        StringAssert.StartsWith(actual, columnType);
        if (columnType == "tinyint")
        {
            Assert.AreEqual("tinyint", actual);
        }
    }

    // Defaults.
    [TestMethod]
    [DataRow(typeof(ApplicationUser))]
    [DataRow(typeof(Appointment))]
    [DataRow(typeof(Notification))]
    [DataRow(typeof(Feedback))]
    [DataRow(typeof(AuditLog))]
    public void CreatedAt_DefaultsToGetUtcDate(Type entity) =>
        Assert.AreEqual("GETUTCDATE()", Prop(entity, "CreatedAt").GetDefaultValueSql());

    [TestMethod]
    [DataRow(typeof(ApplicationUser))]
    [DataRow(typeof(WorkoutPlan))]
    [DataRow(typeof(DietPlan))]
    public void IsActive_DefaultsToTrue_ButEfAlwaysSendsTheValue(Type entity)
    {
        var property = Prop(entity, "IsActive");

        Assert.IsTrue((bool)property.GetDefaultValue()!);
        Assert.AreEqual(ValueGenerated.Never, property.ValueGenerated, "An explicit false must not be replaced by the default.");
    }

    [TestMethod]
    public void IsRead_DefaultsToFalse()
    {
        var property = Prop(typeof(Notification), "IsRead");

        Assert.IsFalse((bool)property.GetDefaultValue()!);
        Assert.AreEqual(ValueGenerated.Never, property.ValueGenerated);
    }
}
