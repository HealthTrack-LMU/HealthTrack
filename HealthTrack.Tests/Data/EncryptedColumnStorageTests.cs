using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HealthTrack.Tests.Data;

/// <summary>
/// REQ-NF-SEC-3.3 at DbContext level: the five *Enc columns hold ciphertext and are wide enough. No service writes these
/// fields yet, so each test encrypts before saving the way a service must, then reads the raw column with SQL on a
/// separate context. Throwaway LocalDB database; Inconclusive when LocalDB is unreachable.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class EncryptedColumnStorageTests
{
    private const string Server = "Server=(localdb)\\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=15";

    private readonly IEncryptionService _enc = new EncryptionService(Options.Create(new EncryptionOptions
    {
        Key = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray())
    }));

    private ServiceProvider? _provider;
    private string _clientId = string.Empty;
    private string _trainerId = string.Empty;

    [TestInitialize]
    public async Task CreateDatabase()
    {
        try
        {
            await using var probe = new SqlConnection($"{Server};Database=master");
            await probe.OpenAsync();
        }
        catch (SqlException ex)
        {
            Assert.Inconclusive($"SQL Server LocalDB is not reachable, so the storage tests were skipped: {ex.Message}");
        }

        var cs = $"{Server};Database=HealthTrack_Tests_{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(cs), ServiceLifetime.Scoped);
        services.AddIdentity<ApplicationUser, IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>().AddDefaultTokenProviders();
        _provider = services.BuildServiceProvider();

        await using var scope = _provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ApplicationDbContext>();
        await db.Database.MigrateAsync();
        await DbSeeder.SeedAsync(db, sp.GetRequiredService<UserManager<ApplicationUser>>(),
            sp.GetRequiredService<RoleManager<IdentityRole>>(), _enc);
        _clientId = await db.Users.Where(u => u.Email == "client@healthtrack.local").Select(u => u.Id).SingleAsync();
        _trainerId = await db.Users.Where(u => u.Email == "trainer@healthtrack.local").Select(u => u.Id).SingleAsync();
    }

    [TestCleanup]
    public async Task DropDatabase()
    {
        if (_provider is null)
        {
            return;
        }

        await using (var scope = _provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureDeletedAsync();
        }

        await _provider.DisposeAsync();
    }

    private async Task<T> WithContextAsync<T>(Func<ApplicationDbContext, Task<T>> action)
    {
        await using var scope = _provider!.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    // Saves one row with the plaintext encrypted into the named column and returns the new row id.
    private Task<int> SaveAsync(string column, string? plaintext) => WithContextAsync(async db =>
    {
        var value = _enc.Encrypt(plaintext);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        switch (column)
        {
            case "NotesEnc":
                var w = new WorkoutLog { ClientId = _clientId, ExerciseName = "Test", LogDate = today.AddDays(-1), DurationMinutes = 10, CaloriesBurned = 10, NotesEnc = value };
                db.WorkoutLogs.Add(w);
                await db.SaveChangesAsync();
                return w.Id;
            case "BloodPressureEnc":
            case "HeartRateEnc":
                var m = new HealthMeasurement { ClientId = _clientId, MeasuredOn = today.AddDays(-100), WeightKg = 80m, HeightCm = 175m };
                if (column == "BloodPressureEnc") { m.BloodPressureEnc = value; } else { m.HeartRateEnc = value; }
                db.HealthMeasurements.Add(m);
                await db.SaveChangesAsync();
                return m.Id;
            case "ReasonEnc":
                var a = new Appointment
                {
                    ClientId = _clientId,
                    ProviderId = _trainerId,
                    StartUtc = DateTime.UtcNow.AddDays(1),
                    EndUtc = DateTime.UtcNow.AddDays(1).AddHours(1),
                    ReasonEnc = value ?? string.Empty
                };
                db.Appointments.Add(a);
                await db.SaveChangesAsync();
                return a.Id;
            default:
                var f = new Feedback { TrainerId = _trainerId, ClientId = _clientId, MessageEnc = value ?? string.Empty };
                db.Feedbacks.Add(f);
                await db.SaveChangesAsync();
                return f.Id;
        }
    });

    private static string TableFor(string column) => column switch
    {
        "NotesEnc" => "WorkoutLogs",
        "BloodPressureEnc" or "HeartRateEnc" => "HealthMeasurements",
        "ReasonEnc" => "Appointments",
        _ => "Feedback"
    };

    // Raw read through a separate context; table and column names are fixed test constants, never user input.
    private Task<string?> RawAsync(string column, int id) => WithContextAsync(async db =>
        (await db.Database.SqlQueryRaw<string?>($"SELECT [{column}] AS [Value] FROM [{TableFor(column)}] WHERE Id = {id}").ToListAsync()).Single());

    private static bool IsBase64(string value) => Convert.TryFromBase64String(value, new byte[value.Length], out _);

    private static string Sample(string column) => column switch
    {
        "BloodPressureEnc" => "120/80",
        "HeartRateEnc" => "72",
        "NotesEnc" => "Felt strong, knee a little sore",
        "ReasonEnc" => "Review my plan before the race",
        _ => "Great progress, keep the routine"
    };

    [TestMethod]
    [DataRow("NotesEnc")]
    [DataRow("BloodPressureEnc")]
    [DataRow("HeartRateEnc")]
    [DataRow("ReasonEnc")]
    [DataRow("MessageEnc")]
    public async Task Column_StoresCiphertext_ThatDecryptsToOriginal(string column)
    {
        var plain = Sample(column);
        var id = await SaveAsync(column, plain);

        var raw = await RawAsync(column, id);

        Assert.IsNotNull(raw);
        Assert.AreNotEqual(plain, raw);
        Assert.IsTrue(IsBase64(raw));
        Assert.AreEqual(plain, _enc.Decrypt(raw));
    }

    [TestMethod]
    [DataRow("NotesEnc")]
    [DataRow("BloodPressureEnc")]
    public async Task Update_StoresNewCiphertext(string column)
    {
        var id = await SaveAsync(column, "120/80");
        var first = await RawAsync(column, id);

        await WithContextAsync(async db =>
        {
            var value = _enc.Encrypt("130/85");
            if (column == "NotesEnc") { (await db.WorkoutLogs.FindAsync(id))!.NotesEnc = value; }
            else { (await db.HealthMeasurements.FindAsync(id))!.BloodPressureEnc = value; }
            return await db.SaveChangesAsync();
        });
        var second = await RawAsync(column, id);

        Assert.AreNotEqual(first, second);
        Assert.AreEqual("130/85", _enc.Decrypt(second));
    }

    [TestMethod]
    [DataRow("NotesEnc")]
    [DataRow("BloodPressureEnc")]
    [DataRow("HeartRateEnc")]
    public async Task NullOrEmpty_IsStoredAsIs(string column)
    {
        Assert.IsNull(await RawAsync(column, await SaveAsync(column, null)));
        Assert.AreEqual("", await RawAsync(column, await SaveAsync(column, "")));
    }

    [TestMethod]
    [DataRow("NotesEnc", 2000)]
    [DataRow("ReasonEnc", 2000)]
    [DataRow("MessageEnc", 2000)]
    [DataRow("BloodPressureEnc", 30)] // 120 UTF-8 bytes: ciphertext still fits nvarchar(200)
    [DataRow("HeartRateEnc", 30)]
    public async Task LongestValue_WithMultiByteCharacters_RoundTrips(string column, int emojiCount)
    {
        var plain = string.Concat(Enumerable.Repeat("😀", emojiCount));
        var id = await SaveAsync(column, plain);

        Assert.AreEqual(plain, _enc.Decrypt(await RawAsync(column, id)));
    }

    [TestMethod]
    public async Task WeightAndHeight_StayUnencrypted_AndBmiIsComputed()
    {
        var id = await SaveAsync("HeartRateEnc", "72");

        var (weight, height) = await WithContextAsync(async db =>
        {
            var w = (await db.Database.SqlQueryRaw<decimal>($"SELECT WeightKg AS [Value] FROM HealthMeasurements WHERE Id = {id}").ToListAsync()).Single();
            var h = (await db.Database.SqlQueryRaw<decimal>($"SELECT HeightCm AS [Value] FROM HealthMeasurements WHERE Id = {id}").ToListAsync()).Single();
            return (w, h);
        });
        var bmi = await WithContextAsync(async db => (await db.HealthMeasurements.FindAsync(id))!.Bmi);

        Assert.AreEqual(80m, weight);
        Assert.AreEqual(175m, height);
        Assert.AreEqual(Math.Round(80m / (1.75m * 1.75m), 1), Math.Round(bmi, 1));
    }
}
