using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Tests.Services;

/// <summary>REQ-FUNC-4.5, REQ-NF-RELY-5.4/5.5: assign, reassign and unassign are all-or-nothing with their alerts and audit row.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AdminUserAssignmentTests : AdminUserServiceTestBase
{
    private string _admin = string.Empty;

    [TestInitialize]
    public void CreateAdmin() => _admin = AddUser("Boss", AppRoles.Administrator);

    private async Task<AdminActionResult> AssignAsync(string client, string? trainer, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
    {
        using var db = Context(interceptors);
        return await Service(db).AssignAsync(_admin, client, trainer!);
    }

    private async Task<AdminActionResult> UnassignAsync(string client, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
    {
        using var db = Context(interceptors);
        return await Service(db).UnassignAsync(_admin, client);
    }

    private static bool IsAlertWithoutKey(Notification n) => n.Type == NotificationType.Alert && n.ReminderKey is null;

    // ---- assign ----

    [TestMethod]
    public async Task Assign_SetsTrainer_NotifiesClientAndTrainer_AndAudits()
    {
        var client = AddUser("Alice Client", AppRoles.Client);
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);

        var result = await AssignAsync(client, trainer);

        Assert.AreEqual(AdminActionOutcome.Done, result.Outcome);
        Assert.AreEqual(trainer, (await Reload(client)).TrainerId);
        Assert.HasCount(1, (await NotificationsOf(client)).Where(IsAlertWithoutKey).ToList());
        Assert.HasCount(1, (await NotificationsOf(trainer)).Where(IsAlertWithoutKey).ToList());
        var audit = (await AuditRows()).Single(a => a.Action == "AdminAssignTrainer");
        Assert.AreEqual(_admin, audit.UserId);
        Assert.Contains(client, audit.Detail!);
        Assert.Contains(trainer, audit.Detail!);
        Assert.DoesNotContain("Alice", audit.Detail!);   // ids only, no names
    }

    [TestMethod]
    public async Task Reassign_MovesTheClient_NotifiesClientNewAndOldTrainer_AndAuditsReassign()
    {
        var oldTrainer = AddUser("Old Coach", AppRoles.Trainer);
        var newTrainer = AddUser("New Coach", AppRoles.Trainer);
        var client = AddUser("Alice Client", AppRoles.Client, trainerId: oldTrainer);

        var result = await AssignAsync(client, newTrainer);

        Assert.AreEqual(AdminActionOutcome.Done, result.Outcome);
        Assert.AreEqual(newTrainer, (await Reload(client)).TrainerId);
        Assert.HasCount(1, await NotificationsOf(client));
        Assert.HasCount(1, await NotificationsOf(newTrainer));
        Assert.HasCount(1, await NotificationsOf(oldTrainer));
        var audit = (await AuditRows()).Single(a => a.Action == "AdminReassignTrainer");
        Assert.Contains(oldTrainer, audit.Detail!);
        Assert.Contains(newTrainer, audit.Detail!);
    }

    [TestMethod]
    public async Task Unassign_ClearsTrainer_NotifiesClientAndOldTrainer_AndAudits()
    {
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        var client = AddUser("Alice Client", AppRoles.Client, trainerId: trainer);

        var result = await UnassignAsync(client);

        Assert.AreEqual(AdminActionOutcome.Done, result.Outcome);
        Assert.IsNull((await Reload(client)).TrainerId);
        Assert.HasCount(1, await NotificationsOf(client));
        Assert.HasCount(1, await NotificationsOf(trainer));
        var audit = (await AuditRows()).Single(a => a.Action == "AdminUnassignTrainer");
        Assert.Contains(client, audit.Detail!);
        Assert.Contains(trainer, audit.Detail!);
    }

    [TestMethod]
    public async Task Notifications_ContainNoHealthData()
    {
        var client = AddUser("Alice Client", AppRoles.Client);
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        await AssignAsync(client, trainer);

        foreach (var n in (await NotificationsOf(client)).Concat(await NotificationsOf(trainer)))
        {
            Assert.IsLessThanOrEqualTo(300, n.Message.Length);
            foreach (var word in new[] { "kg", "BMI", "calorie", "blood", "heart" })
                Assert.IsFalse(n.Message.Contains(word, StringComparison.OrdinalIgnoreCase), $"'{word}' found in: {n.Message}");
        }
    }

    // ---- refused cases ----

    [TestMethod]
    public async Task Assign_TheSameTrainerAgain_IsAFriendlyNoOp()
    {
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        var client = AddUser("Alice Client", AppRoles.Client, trainerId: trainer);

        var result = await AssignAsync(client, trainer);

        Assert.AreEqual(AdminActionOutcome.NoChange, result.Outcome);
        Assert.HasCount(0, await NotificationsOf(client));
        Assert.HasCount(0, await AuditRows());
    }

    [TestMethod]
    public async Task Unassign_AClientWithoutTrainer_IsAFriendlyNoOp()
    {
        var client = AddUser("Alice Client", AppRoles.Client);

        var result = await UnassignAsync(client);

        Assert.AreEqual(AdminActionOutcome.NoChange, result.Outcome);
        Assert.HasCount(0, await AuditRows());
    }

    [TestMethod]
    public async Task Assign_TargetThatIsNotAClient_IsRefused()
    {
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        var otherTrainer = AddUser("Other Trainer", AppRoles.Trainer);

        var result = await AssignAsync(otherTrainer, trainer);

        Assert.AreEqual(AdminActionOutcome.Refused, result.Outcome);
        Assert.IsNull((await Reload(otherTrainer)).TrainerId);
    }

    [TestMethod]
    [DataRow(AppRoles.Client)]
    [DataRow(AppRoles.Administrator)]
    public async Task Assign_ToSomeoneWhoIsNotATrainer_IsRefused(string role)
    {
        var notTrainer = AddUser("Not Trainer", role);
        var client = AddUser("Alice Client", AppRoles.Client);

        var result = await AssignAsync(client, notTrainer);

        Assert.AreEqual(AdminActionOutcome.Refused, result.Outcome);
        Assert.IsNull((await Reload(client)).TrainerId);
        Assert.HasCount(0, await AuditRows());
    }

    [TestMethod]
    public async Task Assign_ToAnInactiveTrainer_IsRefused()
    {
        var trainer = AddUser("Retired Coach", AppRoles.Trainer, active: false);
        var client = AddUser("Alice Client", AppRoles.Client);

        var result = await AssignAsync(client, trainer);

        Assert.AreEqual(AdminActionOutcome.Refused, result.Outcome);
        Assert.IsNull((await Reload(client)).TrainerId);
    }

    [TestMethod]
    public async Task Assign_AnInactiveClient_IsRefused()
    {
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        var client = AddUser("Gone Client", AppRoles.Client, active: false);

        var result = await AssignAsync(client, trainer);

        Assert.AreEqual(AdminActionOutcome.Refused, result.Outcome);
        Assert.IsNull((await Reload(client)).TrainerId);
    }

    [TestMethod]
    public async Task Assign_UnknownIds_AreRefusedOrNotFound_WithoutChanges()
    {
        var client = AddUser("Alice Client", AppRoles.Client);
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);

        var noClient = await AssignAsync("no-such-client", trainer);
        var noTrainer = await AssignAsync(client, "no-such-trainer");
        var blankTrainer = await AssignAsync(client, "");
        var unassignUnknown = await UnassignAsync("no-such-client");

        Assert.AreEqual(AdminActionOutcome.NotFound, noClient.Outcome);
        Assert.AreEqual(AdminActionOutcome.Refused, noTrainer.Outcome);
        Assert.AreEqual(AdminActionOutcome.Refused, blankTrainer.Outcome);
        Assert.AreEqual(AdminActionOutcome.NotFound, unassignUnknown.Outcome);
        Assert.IsNull((await Reload(client)).TrainerId);
        Assert.HasCount(0, await AuditRows());
    }

    // ---- atomicity (REQ-NF-RELY-5.4, 5.5) ----

    [TestMethod]
    public async Task Assign_WhenTheTrainerNotificationFails_RollsEverythingBack()
    {
        var client = AddUser("Alice Client", AppRoles.Client);
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        // NotificationService catches this and returns AddResult.Failed, after the client's alert was already saved.
        var fail = new FailingSaveInterceptor(e => e.State == EntityState.Added && e.Entity is Notification n && n.UserId == trainer);

        var result = await AssignAsync(client, trainer, fail);

        Assert.AreEqual(AdminActionOutcome.Failed, result.Outcome);
        Assert.DoesNotContain("SECRET-SQL-DETAIL", result.Message);
        Assert.IsNull((await Reload(client)).TrainerId);
        Assert.HasCount(0, await NotificationsOf(client));
        Assert.HasCount(0, await NotificationsOf(trainer));
        Assert.HasCount(0, await AuditRows());
    }

    [TestMethod]
    public async Task Assign_WhenTheClientNotificationFails_RollsEverythingBack()
    {
        var client = AddUser("Alice Client", AppRoles.Client);
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        var fail = new FailingSaveInterceptor(e => e.State == EntityState.Added && e.Entity is Notification n && n.UserId == client);

        var result = await AssignAsync(client, trainer, fail);

        Assert.AreEqual(AdminActionOutcome.Failed, result.Outcome);
        Assert.IsNull((await Reload(client)).TrainerId);
        Assert.HasCount(0, await AuditRows());
    }

    [TestMethod]
    public async Task Reassign_WhenTheOldTrainerNotificationFails_KeepsTheOldAssignment()
    {
        var oldTrainer = AddUser("Old Coach", AppRoles.Trainer);
        var newTrainer = AddUser("New Coach", AppRoles.Trainer);
        var client = AddUser("Alice Client", AppRoles.Client, trainerId: oldTrainer);
        var fail = new FailingSaveInterceptor(e => e.State == EntityState.Added && e.Entity is Notification n && n.UserId == oldTrainer);

        var result = await AssignAsync(client, newTrainer, fail);

        Assert.AreEqual(AdminActionOutcome.Failed, result.Outcome);
        Assert.AreEqual(oldTrainer, (await Reload(client)).TrainerId);
        Assert.HasCount(0, await NotificationsOf(client));
        Assert.HasCount(0, await NotificationsOf(newTrainer));
        Assert.HasCount(0, await AuditRows());
    }

    [TestMethod]
    public async Task Assign_WhenTheAuditRowFails_LeavesNoAssignmentAndNoNotifications()
    {
        var client = AddUser("Alice Client", AppRoles.Client);
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        var fail = new FailingSaveInterceptor(e => e.State == EntityState.Added && e.Entity is AuditLog);

        var result = await AssignAsync(client, trainer, fail);

        Assert.AreEqual(AdminActionOutcome.Failed, result.Outcome);
        Assert.IsNull((await Reload(client)).TrainerId);
        Assert.HasCount(0, await NotificationsOf(client));
        Assert.HasCount(0, await NotificationsOf(trainer));
    }

    [TestMethod]
    public async Task Assign_WhenTheUserUpdateHitsAConcurrencyError_IsFriendly_AndChangesNothing()
    {
        var client = AddUser("Alice Client", AppRoles.Client);
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        var fail = new FailingSaveInterceptor(e => e.State == EntityState.Modified && e.Entity is ApplicationUser, concurrency: true);

        var result = await AssignAsync(client, trainer, fail);

        Assert.AreEqual(AdminActionOutcome.Failed, result.Outcome);
        Assert.IsNull((await Reload(client)).TrainerId);
        Assert.HasCount(0, await AuditRows());
    }

    [TestMethod]
    public async Task Unassign_WhenTheAuditRowFails_KeepsTheTrainer()
    {
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        var client = AddUser("Alice Client", AppRoles.Client, trainerId: trainer);
        var fail = new FailingSaveInterceptor(e => e.State == EntityState.Added && e.Entity is AuditLog);

        var result = await UnassignAsync(client, fail);

        Assert.AreEqual(AdminActionOutcome.Failed, result.Outcome);
        Assert.AreEqual(trainer, (await Reload(client)).TrainerId);
        Assert.HasCount(0, await NotificationsOf(client));
        Assert.HasCount(0, await NotificationsOf(trainer));
    }
}
