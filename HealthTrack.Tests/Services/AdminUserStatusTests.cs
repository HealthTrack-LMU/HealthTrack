using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Services;

/// <summary>REQ-FUNC-4.3, BR-09: deactivate and reactivate, with the self and last-Administrator guards.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AdminUserStatusTests : AdminUserServiceTestBase
{
    [TestMethod]
    public async Task Deactivate_FlipsTheFlag_KeepsEveryHistoryRow_AndAudits()
    {
        var admin = AddUser("Boss", AppRoles.Administrator);
        var client = AddUser("Alice Client", AppRoles.Client);
        using (var seed = Context())
        {
            var workout = ValidWorkoutLog(); workout.ClientId = client;
            var meal = ValidMealLog(); meal.ClientId = client;
            var measurement = ValidMeasurement(); measurement.ClientId = client;
            seed.AddRange(workout, meal, measurement);
            seed.SaveChanges();
        }

        AdminActionResult result;
        using (var db = Context()) result = await Service(db).DeactivateAsync(admin, client);

        Assert.AreEqual(AdminActionOutcome.Done, result.Outcome);
        Assert.IsFalse((await Reload(client)).IsActive);
        using var check = Context();
        Assert.AreEqual(1, await check.WorkoutLogs.CountAsync(l => l.ClientId == client));
        Assert.AreEqual(1, await check.MealLogs.CountAsync(l => l.ClientId == client));
        Assert.AreEqual(1, await check.HealthMeasurements.CountAsync(m => m.ClientId == client));
        var audit = (await AuditRows()).Single(a => a.Action == "AdminDeactivateUser");
        Assert.AreEqual(admin, audit.UserId);
        Assert.AreEqual(client, audit.Detail);
    }

    [TestMethod]
    public async Task Reactivate_FlipsTheFlagBack_AndAudits()
    {
        var admin = AddUser("Boss", AppRoles.Administrator);
        var client = AddUser("Alice Client", AppRoles.Client, active: false);

        AdminActionResult result;
        using (var db = Context()) result = await Service(db).ReactivateAsync(admin, client);

        Assert.AreEqual(AdminActionOutcome.Done, result.Outcome);
        Assert.IsTrue((await Reload(client)).IsActive);
        var audit = (await AuditRows()).Single(a => a.Action == "AdminReactivateUser");
        Assert.AreEqual(client, audit.Detail);
    }

    [TestMethod]
    public async Task Repeating_Deactivate_Or_Reactivate_IsAFriendlyNoOp_WithNoSecondAuditRow()
    {
        var admin = AddUser("Boss", AppRoles.Administrator);
        var gone = AddUser("Gone", AppRoles.Client, active: false);
        var here = AddUser("Here", AppRoles.Client);

        AdminActionResult again1, again2;
        using (var db = Context()) again1 = await Service(db).DeactivateAsync(admin, gone);
        using (var db = Context()) again2 = await Service(db).ReactivateAsync(admin, here);

        Assert.AreEqual(AdminActionOutcome.NoChange, again1.Outcome);
        Assert.AreEqual(AdminActionOutcome.NoChange, again2.Outcome);
        Assert.IsFalse(string.IsNullOrWhiteSpace(again1.Message));
        Assert.HasCount(0, await AuditRows());
    }

    [TestMethod]
    public async Task UnknownId_IsNotFound_ForBothActions()
    {
        var admin = AddUser("Boss", AppRoles.Administrator);
        using var db = Context();

        var deactivate = await Service(db).DeactivateAsync(admin, "no-such-id");
        var reactivate = await Service(db).ReactivateAsync(admin, "no-such-id");

        Assert.AreEqual(AdminActionOutcome.NotFound, deactivate.Outcome);
        Assert.AreEqual(AdminActionOutcome.NotFound, reactivate.Outcome);
    }

    [TestMethod]
    public async Task AdministratorCannotDeactivateOwnAccount()
    {
        var admin = AddUser("Boss", AppRoles.Administrator);
        AddUser("Second Boss", AppRoles.Administrator);
        AdminActionResult result;
        using (var db = Context()) result = await Service(db).DeactivateAsync(admin, admin);

        Assert.AreEqual(AdminActionOutcome.Refused, result.Outcome);
        Assert.Contains("own account", result.Message);
        Assert.IsTrue((await Reload(admin)).IsActive);
        Assert.HasCount(0, await AuditRows());
    }

    [TestMethod]
    public async Task TheLastActiveAdministrator_CannotBeDeactivated()
    {
        // The actor is an Administrator who was deactivated a moment ago; the target is the only active one left.
        var actor = AddUser("Old Boss", AppRoles.Administrator, active: false);
        var last = AddUser("Last Boss", AppRoles.Administrator);
        AdminActionResult result;
        using (var db = Context()) result = await Service(db).DeactivateAsync(actor, last);

        Assert.AreEqual(AdminActionOutcome.Refused, result.Outcome);
        Assert.Contains("last active Administrator", result.Message);
        Assert.IsTrue((await Reload(last)).IsActive);
    }

    [TestMethod]
    public async Task AnotherAdministrator_CanBeDeactivated_WhileOneStaysActive()
    {
        var admin = AddUser("Boss", AppRoles.Administrator);
        var other = AddUser("Second Boss", AppRoles.Administrator);
        AdminActionResult result;
        using (var db = Context()) result = await Service(db).DeactivateAsync(admin, other);

        Assert.AreEqual(AdminActionOutcome.Done, result.Outcome);
        Assert.IsFalse((await Reload(other)).IsActive);
    }

    [TestMethod]
    public async Task DeactivatingATrainer_KeepsTheirClientsAssigned()
    {
        var admin = AddUser("Boss", AppRoles.Administrator);
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        var client = AddUser("Alice Client", AppRoles.Client, trainerId: trainer);
        using (var db = Context()) await Service(db).DeactivateAsync(admin, trainer);

        Assert.AreEqual(trainer, (await Reload(client)).TrainerId);
    }

    // REQ-NF-RELY-5.4/5.5: the flag change and its audit row are saved together; a failed audit leaves the user active.
    [TestMethod]
    public async Task Deactivate_WhenTheAuditRowCannotBeSaved_ChangesNothing_AndSaysSoFriendly()
    {
        var admin = AddUser("Boss", AppRoles.Administrator);
        var client = AddUser("Alice Client", AppRoles.Client);
        var fail = new FailingSaveInterceptor(e => e.State == EntityState.Added && e.Entity is AuditLog);

        AdminActionResult result;
        using (var db = Context(fail)) result = await Service(db).DeactivateAsync(admin, client);

        Assert.AreEqual(AdminActionOutcome.Failed, result.Outcome);
        Assert.DoesNotContain("SECRET-SQL-DETAIL", result.Message);
        Assert.IsTrue((await Reload(client)).IsActive);
        Assert.HasCount(0, await AuditRows());
    }
}
