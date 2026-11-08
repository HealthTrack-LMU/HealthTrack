using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using static HealthTrack.Tests.Models.TestData;

namespace HealthTrack.Tests.Services;

/// <summary>
/// Shared setup for the AdminUserService tests: a throwaway LocalDB database (real migrations, deleted afterwards),
/// user builders and a way to make a save fail on purpose. Inconclusive when LocalDB is unreachable.
/// </summary>
public abstract class AdminUserServiceTestBase
{
    private const string Server = "Server=(localdb)\\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=15";

    private string _connectionString = string.Empty;
    private bool _created;
    private int _counter;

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

        _connectionString = $"{Server};Database=HealthTrack_Tests_{Guid.NewGuid():N};MultipleActiveResultSets=true";
        _created = true;
        using var db = Context();
        db.Database.Migrate();
    }

    [TestCleanup]
    public void DropDatabase()
    {
        if (_created)
        {
            using var db = Context();
            db.Database.EnsureDeleted();
        }
    }

    /// <summary>A new context on the test database; interceptors can make a save fail on purpose.</summary>
    protected ApplicationDbContext Context(params IInterceptor[] interceptors)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(_connectionString);
        if (interceptors.Length > 0)
        {
            options.AddInterceptors(interceptors);
        }

        return new ApplicationDbContext(options.Options);
    }

    /// <summary>The service under test with the real notification and audit services on the same context.</summary>
    protected static AdminUserService Service(ApplicationDbContext db) =>
        new(db, null!, new NotificationService(db), new AuditService(db, TimeProvider.System), NullLogger<AdminUserService>.Instance);

    /// <summary>Adds a user in one role (no password) and returns the id.</summary>
    protected string AddUser(
        string fullName, string role, bool active = true, string? trainerId = null, string? email = null, string? specialty = null)
    {
        using var db = Context();
        var user = ValidUser();
        var key = $"user{Interlocked.Increment(ref _counter)}";
        user.UserName = email ?? $"{key}@example.com";
        user.Email = email ?? $"{key}@example.com";
        user.FullName = fullName;
        user.IsActive = active;
        user.TrainerId = trainerId;
        user.Specialty = specialty;
        db.Users.Add(user);

        var roleRow = db.Roles.FirstOrDefault(r => r.Name == role)
            ?? db.Roles.Add(new IdentityRole { Name = role, NormalizedName = role.ToUpperInvariant() }).Entity;
        db.SaveChanges();
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = roleRow.Id });
        db.SaveChanges();
        return user.Id;
    }

    /// <summary>Runs a call on a logging context and returns the SQL text of every command it sent.</summary>
    protected async Task<List<string>> CaptureSqlAsync(Func<ApplicationDbContext, Task> call)
    {
        var messages = new List<string>();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(_connectionString);
        options.LogTo(m => { lock (messages) { messages.Add(m); } },
            [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted],
            Microsoft.Extensions.Logging.LogLevel.Information);
        using (var db = new ApplicationDbContext(options.Options))
        {
            await call(db);
        }

        Assert.IsNotEmpty(messages, "No SQL was captured; the logging hook did not work.");
        // Log text: category line, "Executed DbCommand ... CommandTimeout='30']" line, then the SQL.
        return messages.Select(m => m[(m.IndexOf('\n', m.IndexOf("CommandTimeout", StringComparison.Ordinal)) + 1)..]).ToList();
    }

    protected async Task<List<Notification>> NotificationsOf(string userId)
    {
        using var db = Context();
        return await db.Notifications.AsNoTracking().Where(n => n.UserId == userId).ToListAsync();
    }

    protected async Task<List<AuditLog>> AuditRows()
    {
        using var db = Context();
        return await db.AuditLogs.AsNoTracking().ToListAsync();
    }

    protected async Task<ApplicationUser> Reload(string userId)
    {
        using var db = Context();
        return await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
    }

    /// <summary>Makes a save throw a database error when the predicate matches an added or modified entity (REQ-NF-RELY-5.5 tests).</summary>
    protected sealed class FailingSaveInterceptor(Func<Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry, bool> shouldFail, bool concurrency = false)
        : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries().Any(shouldFail))
            {
                throw concurrency
                    ? new DbUpdateConcurrencyException("simulated concurrency failure")
                    : new DbUpdateException("simulated save failure SECRET-SQL-DETAIL");
            }

            return ValueTask.FromResult(result);
        }
    }
}
