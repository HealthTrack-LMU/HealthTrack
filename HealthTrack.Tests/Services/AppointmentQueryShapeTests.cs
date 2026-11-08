using System.Text.RegularExpressions;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Services;

/// <summary>
/// REQ-FUNC-6.4, REQ-NF-SEC-3.3: captures the SQL the overlap check really sends (same technique as QueryShapeTests).
/// It must filter on provider, status and the time range with strict comparisons, use parameters,
/// run as one command, and never read an encrypted column such as ReasonEnc.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentQueryShapeTests
{
    private const string Server = "Server=(localdb)\\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=15";
    private static readonly string[] EncryptedColumns = ["NotesEnc", "ReasonEnc", "BloodPressureEnc", "HeartRateEnc", "MessageEnc"];
    private static readonly DateTime Ten = new(2030, 1, 1, 10, 0, 0, DateTimeKind.Utc);

    private string _connectionString = string.Empty;
    private bool _created;
    private string _provider = string.Empty;
    private string _client = string.Empty;
    private int _approvedId;
    private int _pendingId;

    [TestInitialize]
    public void CreateDatabase()
    {
        try
        {
            using var probe = new SqlConnection($"{Server};Database=master");
            probe.Open();
        }
        catch (SqlException ex)
        {
            Assert.Inconclusive($"SQL Server LocalDB (localdb)\\MSSQLLocalDB is not reachable, so the database tests were skipped: {ex.Message}");
        }

        _connectionString = $"{Server};Database=HealthTrack_Tests_{Guid.NewGuid():N}";
        _created = true;
        using var db = Context(null);
        db.Database.EnsureCreated();

        _provider = AddUser(db, "Tess Trainer", AppRoles.Trainer);
        _client = AddUser(db, "Alice Client", AppRoles.Client);

        // Approved 10:00-11:00 and Pending 10:30-11:00; the encrypted reason is filled on purpose.
        var approved = new Appointment { ClientId = _client, ProviderId = _provider, ReasonEnc = "enc-reason", Status = AppointmentStatus.Approved, StartUtc = Ten, EndUtc = Ten.AddHours(1) };
        var pending = new Appointment { ClientId = _client, ProviderId = _provider, ReasonEnc = "enc-reason", Status = AppointmentStatus.Pending, StartUtc = Ten.AddMinutes(30), EndUtc = Ten.AddHours(1) };
        db.AddRange(approved, pending);
        db.SaveChanges();
        _approvedId = approved.Id;
        _pendingId = pending.Id;
    }

    [TestCleanup]
    public void DropDatabase()
    {
        if (_created)
        {
            using var db = Context(null);
            db.Database.EnsureDeleted();
        }
    }

    private ApplicationDbContext Context(List<string>? sink)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(_connectionString);
        if (sink is not null)
        {
            options.LogTo(message => { lock (sink) { sink.Add(message); } }, [RelationalEventId.CommandExecuted], Microsoft.Extensions.Logging.LogLevel.Information);
        }

        return new ApplicationDbContext(options.Options);
    }

    private static string AddUser(ApplicationDbContext db, string fullName, string role)
    {
        var user = ValidUser();
        var key = fullName.Replace(' ', '.').ToLowerInvariant();
        user.UserName = key;
        user.Email = $"{key}@example.com";
        user.FullName = fullName;
        db.Users.Add(user);
        var roleRow = db.Roles.FirstOrDefault(r => r.Name == role) ?? db.Roles.Add(new IdentityRole { Name = role, NormalizedName = role.ToUpperInvariant() }).Entity;
        db.SaveChanges();
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = roleRow.Id });
        db.SaveChanges();
        return user.Id;
    }

    // Runs one call against a logging context and returns the SQL text of every command (without the parameter values line).
    private async Task<List<string>> CaptureAsync(Func<ApplicationDbContext, Task> call)
    {
        var messages = new List<string>();
        using (var db = Context(messages))
        {
            await call(db);
        }

        Assert.IsNotEmpty(messages, "No SQL was captured; the logging hook did not work.");
        // The log text is: category line, "Executed DbCommand ... [Parameters=...]" line, then the SQL.
        return messages.Select(m => m[(m.IndexOf('\n', m.IndexOf("CommandTimeout", StringComparison.Ordinal)) + 1)..]).ToList();
    }

    // An AppointmentService for the overlap check; the other collaborators are not used on these paths.
    private static AppointmentService Service(ApplicationDbContext db) => new(db, null!, null!, null!);

    // The predicate every overlap query must carry.
    private void AssertOverlapPredicate(string sql)
    {
        StringAssert.Contains(sql, "Appointments");
        Assert.IsTrue(Regex.IsMatch(sql, @"\[ProviderId\] = @"), "ProviderId must be a parameter.\n" + sql);
        Assert.Contains("[Status]", sql, "Status filter missing.");
        Assert.IsTrue(Regex.IsMatch(sql, @"\[StartUtc\] < @"), "StartUtc < end parameter missing.\n" + sql);
        Assert.IsTrue(Regex.IsMatch(sql, @"\[EndUtc\] > @"), "EndUtc > start parameter missing.\n" + sql);
        Assert.DoesNotContain(_provider, sql, "The provider id must not be written into the SQL.");
        Assert.IsFalse(Regex.IsMatch(sql, @"'\d{4}-\d{2}-\d{2}"), "A date was written into the SQL.\n" + sql);
    }

    private static void AssertNoEncryptedColumn(IEnumerable<string> sql)
    {
        var text = string.Join("\n", sql);
        foreach (var column in EncryptedColumns)
            Assert.DoesNotContain(column, text, $"The overlap check read {column}.");
    }

    [TestMethod]
    public async Task HasOverlapAsync_SendsOneParameterisedQuery_WithStrictRangeAndNoEncryptedColumn()
    {
        var sql = await CaptureAsync(async db =>
            Assert.IsTrue(await Service(db).HasOverlapAsync(_provider, Ten.AddMinutes(30), Ten.AddHours(1))));

        Assert.HasCount(1, sql);
        AssertOverlapPredicate(sql[0]);
        AssertNoEncryptedColumn(sql);
    }

    [TestMethod]
    public async Task FindConflictAsync_SendsOneParameterisedQuery_WithoutSelectingReasonEnc()
    {
        var sql = await CaptureAsync(async db =>
        {
            var conflict = await Service(db).FindConflictAsync(_provider, Ten.AddMinutes(30), Ten.AddHours(1));
            Assert.AreEqual(_approvedId, conflict!.Id);
            Assert.AreEqual(Ten, conflict.StartUtc);
            Assert.AreEqual(Ten.AddHours(1), conflict.EndUtc);
        });

        Assert.HasCount(1, sql);
        AssertOverlapPredicate(sql[0]);
        AssertNoEncryptedColumn(sql);
    }

    // ApproveAsync reaches the same check; here it ends in a conflict, so only reads happen.
    [TestMethod]
    public async Task ApproveAsync_ConflictCheck_IsOneQueryThatNeverReadsAnEncryptedColumn()
    {
        var sql = await CaptureAsync(async db =>
        {
            var result = await Service(db).ApproveAsync(_pendingId, _provider);
            Assert.AreEqual(TransitionOutcome.Conflict, result.Outcome);
        });

        var conflictChecks = sql.Where(s => Regex.IsMatch(s, @"\[StartUtc\] < @") && Regex.IsMatch(s, @"\[EndUtc\] > @")).ToList();
        Assert.HasCount(1, conflictChecks, string.Join("\n---\n", sql));
        AssertOverlapPredicate(conflictChecks[0]);
        Assert.DoesNotContain("ReasonEnc", conflictChecks[0]);
    }

    [TestMethod]
    public async Task FindConflictAsync_WithExcludeId_AddsAnIdNotEqualParameterPredicate()
    {
        var sql = await CaptureAsync(async db =>
            Assert.IsNull(await Service(db).FindConflictAsync(_provider, Ten.AddMinutes(30), Ten.AddHours(1), excludeId: _approvedId)));

        Assert.HasCount(1, sql);
        Assert.IsTrue(Regex.IsMatch(sql[0], @"\[Id\] <> @"), sql[0]);
        AssertNoEncryptedColumn(sql);
    }
}
