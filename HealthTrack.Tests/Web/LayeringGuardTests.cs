using HealthTrack.Services;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Tests.Web;

/// <summary>Architecture guard (REQ-NF-SEC-3.3): only services touch IEncryptionService, never controllers.</summary>
[TestClass]
public class LayeringGuardTests
{
    [TestMethod]
    public void NoController_TakesIEncryptionService()
    {
        var offenders = typeof(Program).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .Where(t => t.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IEncryptionService))))
            .Select(t => t.Name)
            .ToList();

        Assert.IsEmpty(offenders, $"Controllers must not use IEncryptionService: {string.Join(", ", offenders)}");
    }

    // REQ-NF-RELY-5.2: the plan and log controllers hold no queries; they call PlanService or LogService.
    [TestMethod]
    public void PlanAndLogControllers_DoNotTakeDbContextOrEncryption()
    {
        string[] names = ["WorkoutPlansController", "DietPlansController", "WorkoutLogsController", "MealLogsController", "MeasurementsController"];
        var controllers = typeof(Program).Assembly.GetTypes().Where(t => names.Contains(t.Name)).ToList();
        Assert.HasCount(names.Length, controllers);

        var offenders = controllers
            .SelectMany(t => t.GetConstructors().SelectMany(c => c.GetParameters())
                .Where(p => p.ParameterType == typeof(HealthTrack.Data.ApplicationDbContext) || p.ParameterType == typeof(IEncryptionService))
                .Select(p => $"{t.Name} takes {p.ParameterType.Name}"))
            .ToList();

        Assert.IsEmpty(offenders, string.Join("; ", offenders));
    }

    // REQ-NF-RELY-5.2: user management queries and transactions live in AdminUserService, not in the controller.
    [TestMethod]
    public void AdminUsersController_DoesNotTakeDbContextOrEncryption()
    {
        var controller = typeof(Program).Assembly.GetTypes().Single(t => t.Name == "AdminUsersController");

        var offenders = controller.GetConstructors().SelectMany(c => c.GetParameters())
            .Where(p => p.ParameterType == typeof(HealthTrack.Data.ApplicationDbContext) || p.ParameterType == typeof(IEncryptionService))
            .Select(p => $"{controller.Name} takes {p.ParameterType.Name}")
            .ToList();

        Assert.IsEmpty(offenders, string.Join("; ", offenders));
        Assert.IsTrue(controller.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(AdminUserService))),
            "AdminUsersController must take AdminUserService.");
    }

    // The dashboards get their figures from DashboardService; the controller holds no queries.
    [TestMethod]
    public void DashboardController_DoesNotTakeDbContextOrEncryption()
    {
        var controller = typeof(Program).Assembly.GetTypes().Single(t => t.Name == "DashboardController");

        var offenders = controller.GetConstructors().SelectMany(c => c.GetParameters())
            .Where(p => p.ParameterType == typeof(HealthTrack.Data.ApplicationDbContext) || p.ParameterType == typeof(IEncryptionService))
            .Select(p => $"{controller.Name} takes {p.ParameterType.Name}")
            .ToList();

        Assert.IsEmpty(offenders, string.Join("; ", offenders));
        Assert.IsTrue(controller.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(DashboardService))),
            "DashboardController must take DashboardService.");
    }

    // BR-03: the Trainer guard asks IAccessScopeService; the controller holds no queries and no encryption.
    [TestMethod]
    public void TrainerController_DoesNotTakeDbContextOrEncryption()
    {
        var controller = typeof(Program).Assembly.GetTypes().Single(t => t.Name == "TrainerController");

        var offenders = controller.GetConstructors().SelectMany(c => c.GetParameters())
            .Where(p => p.ParameterType == typeof(HealthTrack.Data.ApplicationDbContext) || p.ParameterType == typeof(IEncryptionService))
            .Select(p => $"{controller.Name} takes {p.ParameterType.Name}")
            .ToList();

        Assert.IsEmpty(offenders, string.Join("; ", offenders));
        Assert.IsTrue(controller.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IAccessScopeService))),
            "TrainerController must check ownership through IAccessScopeService.");
    }

    // The feedback POST only calls FeedbackService (which encrypts); the controller holds no queries and no encryption.
    [TestMethod]
    public void FeedbackController_TakesOnlyFeedbackService()
    {
        var controller = typeof(Program).Assembly.GetTypes().Single(t => t.Name == "FeedbackController");

        var parameters = controller.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType).ToList();

        CollectionAssert.AreEqual(new[] { typeof(FeedbackService) }, parameters);
    }

    // The Trainer's client pages read through TrainerClientService and ProgressService, never the DbContext directly.
    [TestMethod]
    public void TrainerController_TakesOnlyServices()
    {
        var controller = typeof(Program).Assembly.GetTypes().Single(t => t.Name == "TrainerController");

        var parameters = controller.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType).ToList();

        Assert.IsTrue(parameters.All(p => p.Namespace == "HealthTrack.Services"), string.Join(", ", parameters.Select(p => p.Name)));
        Assert.Contains(typeof(TrainerClientService), parameters);
    }

    // Appointment queries and decryption live in AppointmentService; the controller only calls it.
    [TestMethod]
    public void AppointmentsController_DoesNotTakeDbContextOrEncryption()
    {
        var controller = typeof(Program).Assembly.GetTypes().Single(t => t.Name == "AppointmentsController");

        var offenders = controller.GetConstructors().SelectMany(c => c.GetParameters())
            .Where(p => p.ParameterType == typeof(HealthTrack.Data.ApplicationDbContext) || p.ParameterType == typeof(IEncryptionService))
            .Select(p => $"{controller.Name} takes {p.ParameterType.Name}")
            .ToList();

        Assert.IsEmpty(offenders, string.Join("; ", offenders));
    }
}
