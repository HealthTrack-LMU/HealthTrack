using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Tests.Services;

/// <summary>FeedbackService.SendAsync (REQ-FUNC-3.4, 8.2, REQ-NF-SEC-3.3, REQ-NF-RELY-5.4/5.5, BR-03, BR-09).</summary>
[TestClass]
[TestCategory("Database")]
public sealed class FeedbackSendTests : AdminUserServiceTestBase
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private const string Secret = "Keep the tempo slow ZZ-FEEDBACK-SECRET";

    private string _trainer = string.Empty;
    private string _client = string.Empty;
    private string _stranger = string.Empty;

    [TestInitialize]
    public void CreateUsers()
    {
        _trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        _client = AddUser("Alice Client", AppRoles.Client, trainerId: _trainer);
        _stranger = AddUser("Stranger Client", AppRoles.Client);
    }

    private async Task<ServiceResult> SendAsync(string clientId, string message, string? userId = null, string? role = AppRoles.Trainer,
        params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
    {
        using var db = Context(interceptors);
        var caller = role is null ? null : userId ?? _trainer;
        return await TrainerClientServiceTests.FeedbackServiceFor(db, caller, role).SendAsync(clientId, message);
    }

    private async Task<List<Feedback>> FeedbackRows() { using var db = Context(); return await db.Feedbacks.AsNoTracking().ToListAsync(); }

    private async Task AssertNothingChanged()
    {
        Assert.IsEmpty(await FeedbackRows());
        Assert.IsEmpty(await NotificationsOf(_client));
        Assert.IsEmpty(await NotificationsOf(_stranger));
        Assert.IsEmpty((await AuditRows()).Where(a => a.Action == "TrainerSentFeedback").ToList());
    }

    // ---- happy path ----

    [TestMethod]
    public async Task Send_StoresCiphertext_NotifiesTheClient_AndWritesAnAuditRowWithoutTheMessage()
    {
        var result = await SendAsync(_client, Secret);

        Assert.AreEqual(ServiceOutcome.Ok, result.Outcome);
        var row = (await FeedbackRows()).Single();
        Assert.AreEqual(_trainer, row.TrainerId);
        Assert.AreEqual(_client, row.ClientId);
        Assert.AreEqual(Now.UtcDateTime, row.CreatedAt);
        Assert.DoesNotContain("ZZ-FEEDBACK-SECRET", row.MessageEnc);
        Assert.AreEqual(Secret, ClientDashboardServiceTests.Enc.Decrypt(row.MessageEnc));

        var alert = (await NotificationsOf(_client)).Single();
        Assert.AreEqual(NotificationType.Alert, alert.Type);
        Assert.IsFalse(alert.IsRead);
        Assert.IsNull(alert.ReminderKey);
        Assert.AreEqual("Tess Trainer left feedback on your progress.", alert.Message);
        Assert.DoesNotContain("ZZ-FEEDBACK-SECRET", alert.Message);

        var audit = (await AuditRows()).Single(a => a.Action == "TrainerSentFeedback");
        Assert.AreEqual(_trainer, audit.UserId);
        Assert.AreEqual(_client, audit.Detail);
    }

    [TestMethod]
    public async Task Send_TrimsTheMessage()
    {
        await SendAsync(_client, "   padded message \r\n ");

        Assert.AreEqual("padded message", ClientDashboardServiceTests.Enc.Decrypt((await FeedbackRows()).Single().MessageEnc));
    }

    [TestMethod]
    public async Task Send_ExactlyOneThousandCharacters_IsAccepted()
    {
        var result = await SendAsync(_client, new string('x', 1000));

        Assert.AreEqual(ServiceOutcome.Ok, result.Outcome);
        Assert.HasCount(1, await FeedbackRows());
    }

    [TestMethod]
    public async Task Send_ToADeactivatedAssignedClient_IsAllowed_BecauseHistoryIsKept()
    {
        var gone = AddUser("Gone Client", AppRoles.Client, active: false, trainerId: _trainer);

        var result = await SendAsync(gone, "A note for the record");

        Assert.AreEqual(ServiceOutcome.Ok, result.Outcome);
    }

    // ---- validation ----

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("\r\n\t ")]
    public async Task Send_EmptyOrWhitespace_IsInvalid_AndNothingIsSavedOrNotified(string message)
    {
        var result = await SendAsync(_client, message);

        Assert.AreEqual(ServiceOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Message", result.Field);
        await AssertNothingChanged();
    }

    [TestMethod]
    public async Task Send_1001Characters_IsInvalid_AndNothingIsSavedOrNotified()
    {
        var result = await SendAsync(_client, new string('x', 1001));

        Assert.AreEqual(ServiceOutcome.Invalid, result.Outcome);
        await AssertNothingChanged();
    }

    // ---- ownership (BR-03) ----

    [TestMethod]
    public async Task Send_ToAnUnassignedOrUnknownClient_IsForbidden_AndNothingIsSavedOrNotified()
    {
        foreach (var id in new[] { _stranger, "no-such-user", "" })
        {
            Assert.AreEqual(ServiceOutcome.Forbidden, (await SendAsync(id, "hello")).Outcome, $"Id '{id}'");
        }

        await AssertNothingChanged();
    }

    [TestMethod]
    public async Task Send_ByAnotherTrainer_OrByNonTrainers_IsForbidden()
    {
        var other = AddUser("Other Trainer", AppRoles.Trainer);
        var admin = AddUser("Boss", AppRoles.Administrator);

        Assert.AreEqual(ServiceOutcome.Forbidden, (await SendAsync(_client, "hello", other)).Outcome);
        Assert.AreEqual(ServiceOutcome.Forbidden, (await SendAsync(_client, "hello", admin, AppRoles.Administrator)).Outcome);
        Assert.AreEqual(ServiceOutcome.Forbidden, (await SendAsync(_client, "hello", _client, AppRoles.Client)).Outcome);
        Assert.AreEqual(ServiceOutcome.Forbidden, (await SendAsync(_client, "hello", null, null)).Outcome);
        await AssertNothingChanged();
    }

    // ---- atomicity (REQ-NF-RELY-5.4, 5.5) ----

    [TestMethod]
    public async Task WhenTheNotificationFails_NoFeedbackRowRemains_AndTheErrorIsFriendly()
    {
        var fail = new FailingSaveInterceptor(e => e.State == EntityState.Added && e.Entity is Notification);

        var result = await SendAsync(_client, Secret, interceptors: [fail]);

        Assert.AreEqual(ServiceOutcome.Failed, result.Outcome);
        Assert.DoesNotContain("SECRET-SQL-DETAIL", result.Message!);
        Assert.DoesNotContain("Exception", result.Message!);
        await AssertNothingChanged();
    }

    [TestMethod]
    public async Task WhenTheFeedbackInsertFails_NoNotificationRemains()
    {
        var fail = new FailingSaveInterceptor(e => e.State == EntityState.Added && e.Entity is Feedback);

        var result = await SendAsync(_client, Secret, interceptors: [fail]);

        Assert.AreEqual(ServiceOutcome.Failed, result.Outcome);
        Assert.DoesNotContain("SECRET-SQL-DETAIL", result.Message!);
        await AssertNothingChanged();
    }

    [TestMethod]
    public async Task WhenTheAuditRowFails_NeitherTheFeedbackNorTheNotificationRemains()
    {
        var fail = new FailingSaveInterceptor(e => e.State == EntityState.Added && e.Entity is AuditLog);

        var result = await SendAsync(_client, Secret, interceptors: [fail]);

        Assert.AreEqual(ServiceOutcome.Failed, result.Outcome);
        await AssertNothingChanged();
    }
}
