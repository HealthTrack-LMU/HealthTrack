using System.Diagnostics;
using System.Text;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

/// <summary>
/// REQ-NF-PERF-1.1: each dashboard loads in under 2 seconds with 1,000 users and 50,000 log records. This opt-in harness builds
/// that dataset in a throwaway LocalDB database, then times the four pages (after a warm-up request) and counts the SQL commands
/// per request. It is skipped unless HEALTHTRACK_PERF=1, because filling the database takes about a minute. Results go to the
/// test output and, if HEALTHTRACK_PERF_OUT is set, to that file.
/// </summary>
[TestClass]
[TestCategory("Database")]
[TestCategory("Performance")]
public sealed class PerformanceTests
{
    private const int Runs = 7;
    private const int LimitMs = 2000;

    private static ApplicationUser NewUser(string email, string name, string? trainerId = null) => new()
    {
        UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email, NormalizedEmail = email.ToUpperInvariant(),
        EmailConfirmed = true, FullName = name, DateOfBirth = new DateOnly(1990, 1, 1), Gender = "Other", HeightCm = 172m,
        PrivacyConsentAt = DateTime.UtcNow, TrainerId = trainerId, IsActive = true, LastLoginAt = DateTime.UtcNow.AddDays(-1)
    };

    // Saves in batches with change detection off, so 50,000 rows take seconds, not minutes.
    private static async Task SaveInBatchesAsync(ApplicationDbContext db, IEnumerable<object> entities)
    {
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        var n = 0;
        foreach (var entity in entities)
        {
            db.Add(entity);
            if (++n % 2000 == 0)
            {
                await db.SaveChangesAsync();
                db.ChangeTracker.Clear();
            }
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    [TestMethod]
    public async Task Dashboards_AtSrsScale_LoadInUnderTwoSeconds()
    {
        if (Environment.GetEnvironmentVariable("HEALTHTRACK_PERF") != "1")
        {
            Assert.Inconclusive("Opt-in performance harness: set HEALTHTRACK_PERF=1 to run it (it builds 1,000 users and 50,000 logs).");
        }

        using var factory = new HealthTrackFactory();
        var admin = await factory.CreateUserAsync("perf-admin@test.local", "Perf@12345", AppRoles.Administrator);
        var today = DateOnly.FromDateTime(DateTime.Today);
        string bigTrainer, smallTrainer, heavyClient;

        // ---- the dataset: 1,000 users, 50,000 log records, plus plans, appointments, feedback, notifications and audit rows ----
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var enc = scope.ServiceProvider.GetRequiredService<IEncryptionService>();
            var clientRole = await db.Roles.SingleAsync(r => r.Name == AppRoles.Client);
            var trainerRole = await db.Roles.SingleAsync(r => r.Name == AppRoles.Trainer);

            var trainers = Enumerable.Range(0, 49).Select(i => NewUser($"perf-t{i}@test.local", $"Perf Trainer {i:00}")).ToList();
            await SaveInBatchesAsync(db, trainers);
            await SaveInBatchesAsync(db, trainers.Select(t => new IdentityUserRole<string> { UserId = t.Id, RoleId = trainerRole.Id }));
            bigTrainer = trainers[0].Id;       // 100 clients: shows how the adherence-per-client calls scale
            smallTrainer = trainers[1].Id;     // about 19 clients: the typical case

            var clients = new List<ApplicationUser>();
            for (var i = 0; i < 950; i++)
            {
                var trainer = i < 100 ? trainers[0].Id : trainers[1 + i % 48].Id;
                clients.Add(NewUser($"perf-c{i}@test.local", $"Perf Client {i:000}", trainer));
            }

            await SaveInBatchesAsync(db, clients);
            await SaveInBatchesAsync(db, clients.Select(c => new IdentityUserRole<string> { UserId = c.Id, RoleId = clientRole.Id }));
            heavyClient = clients[0].Id;

            // Plans: every client has a workout plan (3 items) and a diet plan (3 items) so adherence has real work to do.
            var plans = new List<object>();
            foreach (var client in clients)
            {
                var wp = new WorkoutPlan { TrainerId = client.TrainerId!, ClientId = client.Id, Title = "Perf plan", IsActive = true, StartDate = today.AddDays(-60), EndDate = today.AddDays(60) };
                foreach (var d in new[] { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday }) wp.Items.Add(new WorkoutPlanItem { DayOfWeek = d, ExerciseName = $"Move {d}", DurationMinutes = 30 });
                var dp = new DietPlan { TrainerId = client.TrainerId!, ClientId = client.Id, Title = "Perf diet", DailyCalorieTarget = 2200, IsActive = true, StartDate = today.AddDays(-60), EndDate = today.AddDays(60) };
                foreach (var t in new[] { MealType.Breakfast, MealType.Lunch, MealType.Dinner }) dp.Items.Add(new DietPlanItem { MealType = t, Description = $"Meal {t}", Calories = 600 });
                plans.Add(wp); plans.Add(dp);
            }

            await SaveInBatchesAsync(db, plans);

            // 50,000 log records: 20,000 workouts, 20,000 meals, 10,000 measurements. The first client is "heavy" (about 500 of them).
            var rng = new Random(42);
            IEnumerable<object> Logs()
            {
                for (var n = 0; n < 50_000; n++)
                {
                    var client = n < 500 ? clients[0] : clients[rng.Next(clients.Count)];
                    var day = today.AddDays(-rng.Next(0, 365));
                    switch (n % 5)
                    {
                        case 0 or 1: yield return new WorkoutLog { ClientId = client.Id, ExerciseName = $"Exercise {rng.Next(40)}", LogDate = day, DurationMinutes = 20 + rng.Next(40), CaloriesBurned = 100 + rng.Next(400), NotesEnc = n % 10 == 0 ? enc.Encrypt("note") : null }; break;
                        case 2 or 3: yield return new MealLog { ClientId = client.Id, MealType = (MealType)(n % 4), Description = $"Meal {rng.Next(60)}", LogDate = day, Calories = 300 + rng.Next(500) }; break;
                        default: yield return new HealthMeasurement { ClientId = client.Id, MeasuredOn = day, WeightKg = 60m + rng.Next(40), HeightCm = 172m, BloodPressureEnc = enc.Encrypt("120/80"), HeartRateEnc = enc.Encrypt("65") }; break;
                    }
                }
            }

            await SaveInBatchesAsync(db, Logs());

            IEnumerable<object> Extras()
            {
                for (var n = 0; n < 2000; n++)
                {
                    var client = clients[rng.Next(clients.Count)];
                    var start = DateTime.UtcNow.AddDays(rng.Next(-90, 90)).Date.AddHours(8 + rng.Next(10));
                    yield return new Appointment { ClientId = client.Id, ProviderId = client.TrainerId!, StartUtc = start, EndUtc = start.AddHours(1), ReasonEnc = enc.Encrypt("reason")!, Status = (AppointmentStatus)(n % 5) };
                    yield return new Feedback { TrainerId = client.TrainerId!, ClientId = client.Id, MessageEnc = enc.Encrypt("feedback")!, CreatedAt = DateTime.UtcNow.AddDays(-rng.Next(60)) };
                    yield return new Notification { UserId = client.Id, Type = NotificationType.Alert, Message = "Perf alert", CreatedAt = DateTime.UtcNow.AddDays(-rng.Next(60)) };
                }

                // 100,000 audit rows, to judge the activity-log query.
                for (var n = 0; n < 100_000; n++)
                {
                    yield return new AuditLog { UserId = clients[n % clients.Count].Id, Action = n % 7 == 0 ? "TrainerViewedClient" : "Login", Detail = null, CreatedAt = DateTime.UtcNow.AddMinutes(-n) };
                }
            }

            await SaveInBatchesAsync(db, Extras());
        }

        // ---- the measurements ----
        // EF logs every executed command at Information; turn that on for the measured host and count the entries per request.
        using var perf = factory.WithWebHostBuilder(b => b.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command", "Information"));
        int Commands() => factory.Logs.Entries.Count(e => e.Category == "Microsoft.EntityFrameworkCore.Database.Command" && e.Message.StartsWith("Executed DbCommand", StringComparison.Ordinal));
        HttpClient As(string id, string role)
        {
            var http = perf.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
            http.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role);
            http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, id);
            return http;
        }

        var report = new StringBuilder();
        report.AppendLine($"Dataset: {Q(factory, db => db.Users.Count())} users, {Q(factory, db => db.WorkoutLogs.Count() + db.MealLogs.Count() + db.HealthMeasurements.Count())} log records, {Q(factory, db => db.AuditLogs.Count())} audit rows.");
        report.AppendLine("page | median ms | max ms | SQL commands | status");
        var failures = new List<string>();
        var pages = new (string Name, HttpClient Http, string Url)[]
        {
            ("Admin dashboard", As(admin, AppRoles.Administrator), "/Dashboard/Admin"),
            ("Client dashboard (heavy client, about 500 logs)", As(heavyClient, AppRoles.Client), "/Dashboard/Client"),
            ("Trainer dashboard (about 19 clients)", As(smallTrainer, AppRoles.Trainer), "/Dashboard/Trainer"),
            ("Trainer dashboard (100 clients)", As(bigTrainer, AppRoles.Trainer), "/Dashboard/Trainer"),
            ("Trainer client detail (heavy client)", As(bigTrainer, AppRoles.Trainer), $"/Trainer/Client/{heavyClient}"),
            ("Trainer client detail, page 2 of all lists", As(bigTrainer, AppRoles.Trainer), $"/Trainer/Client/{heavyClient}?workoutPage=2&mealPage=2&measurementPage=2"),
            ("Admin user list, page 2", As(admin, AppRoles.Administrator), "/Admin/Users?page=2"),
            ("Client weight chart feed (30 days)", As(heavyClient, AppRoles.Client), "/Progress/WeightData?days=30"),
            ("Client weight chart feed (365 days)", As(heavyClient, AppRoles.Client), "/Progress/WeightData?days=365")
        };

        foreach (var (name, http, url) in pages)
        {
            using (http)
            {
                (await http.GetAsync(url)).EnsureSuccessStatusCode();   // warm-up: JIT, plan cache, connection pool
                var times = new List<long>();
                var commands = 0;
                for (var i = 0; i < Runs; i++)
                {
                    var before = Commands();
                    var watch = Stopwatch.StartNew();
                    var response = await http.GetAsync(url);
                    var body = await response.Content.ReadAsStringAsync();
                    watch.Stop();
                    response.EnsureSuccessStatusCode();
                    Assert.IsGreaterThan(0, body.Length);
                    times.Add(watch.ElapsedMilliseconds);
                    commands = Commands() - before;
                }

                times.Sort();
                var median = times[times.Count / 2];
                report.AppendLine($"{name} | {median} | {times[^1]} | {commands} | {(median < LimitMs ? "within 2 s" : "OVER 2 s")}");
                if (median >= LimitMs) failures.Add($"{name}: median {median} ms");
            }
        }

        // The activity-log query on its own, with 100,000 audit rows.
        using (var scope = factory.Services.CreateScope())
        {
            var audit = scope.ServiceProvider.GetRequiredService<IAuditService>();
            await audit.GetLatestAsync();
            var times = new List<long>();
            for (var i = 0; i < Runs; i++)
            {
                var watch = Stopwatch.StartNew();
                var rows = await audit.GetLatestAsync();
                watch.Stop();
                Assert.HasCount(50, rows);
                times.Add(watch.ElapsedMilliseconds);
            }

            times.Sort();
            report.AppendLine($"GetLatestAsync(50) alone with 100,000+ audit rows | {times[times.Count / 2]} | {times[^1]} | 1 | (index decision input)");
        }

        var text = report.ToString();
        Console.WriteLine(text);
        if (Environment.GetEnvironmentVariable("HEALTHTRACK_PERF_OUT") is { Length: > 0 } path)
        {
            await File.WriteAllTextAsync(path, text);
        }

        Assert.IsEmpty(failures, "REQ-NF-PERF-1.1 limit (2 s) breached: " + string.Join("; ", failures) + Environment.NewLine + text);
    }

    private static T Q<T>(HealthTrackFactory factory, Func<ApplicationDbContext, T> query)
    {
        using var scope = factory.Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
