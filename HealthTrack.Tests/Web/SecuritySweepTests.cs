using System.Net;
using System.Reflection;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HealthTrack.Tests.Web;

/// <summary>
/// Final security sweep (BR-02, BR-03, BR-08, REQ-NF-SEC-3.5, 3.6, 3.10). One world with three Clients (A is assigned to
/// Trainer T, B to Trainer T2, C to nobody), each holding distinctive "sentinel" text in every kind of private record. Every GET
/// route is requested as every caller; no page may show a sentinel the caller must not see.
/// </summary>
[TestClass]
[TestCategory("Database")]
public sealed class SecuritySweepTests
{
    private const string Password = "Sweep@12345";

    private sealed record Sentinels(string Name, string Exercise, string Note, string Meal, string Bp, string Weight, string Feedback, string Reason, string Plan, string Alert)
    {
        // Everything except the account name (account details are allowed to Administrators, BR-08).
        public IEnumerable<string> Private => [Exercise, Note, Meal, Bp, Weight, Feedback, Reason, Plan, Alert];
        public IEnumerable<string> All => [Name, .. Private];
    }

    private sealed class World : IDisposable
    {
        public required HealthTrackFactory F { get; init; }
        public required string Admin { get; init; }
        public required string T { get; init; }
        public required string T2 { get; init; }
        public required string A { get; init; }
        public required string B { get; init; }
        public required string C { get; init; }
        public required Sentinels SA { get; init; }
        public required Sentinels SB { get; init; }
        public required Sentinels SC { get; init; }
        public required Dictionary<string, int> Ids { get; init; }
        public void Dispose() => F.Dispose();
    }

    private static Sentinels Make(string x, string bp, string weight) =>
        new($"Sentinel{x}Name", $"SENTINEL-WORKOUT-{x}", $"SENTINEL-NOTE-{x}", $"SENTINEL-MEAL-{x}", bp, weight,
            $"SENTINEL-FEEDBACK-{x}", $"SENTINEL-REASON-{x}", $"SENTINEL-PLAN-{x}", $"SENTINEL-ALERT-{x}");

    private static async Task<World> BuildAsync()
    {
        var f = new HealthTrackFactory();
        var admin = await f.CreateUserAsync("sweep-admin@test.local", Password, AppRoles.Administrator);
        var t = await f.CreateUserAsync("sweep-t@test.local", Password, AppRoles.Trainer);
        var t2 = await f.CreateUserAsync("sweep-t2@test.local", Password, AppRoles.Trainer);
        var a = await f.CreateUserAsync("sweep-a@test.local", Password, AppRoles.Client);
        var b = await f.CreateUserAsync("sweep-b@test.local", Password, AppRoles.Client);
        var c = await f.CreateUserAsync("sweep-c@test.local", Password, AppRoles.Client);
        var sa = Make("A", "171/91", "101.7");
        var sb = Make("B", "172/92", "102.7");
        var sc = Make("C", "173/93", "103.7");
        var ids = new Dictionary<string, int>();
        var today = DateOnly.FromDateTime(DateTime.Today);

        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var enc = scope.ServiceProvider.GetRequiredService<IEncryptionService>();

            foreach (var (id, s, trainer) in new[] { (a, sa, t), (b, sb, t2), (c, sc, (string?)null) })
            {
                var user = db.Users.Single(u => u.Id == id);
                user.FullName = s.Name;
                user.TrainerId = trainer;
            }

            await db.SaveChangesAsync();

            var rows = new List<(string Key, Sentinels S, string Client, string? Trainer)> { ("A", sa, a, t), ("B", sb, b, t2), ("C", sc, c, t2) };
            foreach (var (key, s, client, trainer) in rows)
            {
                var wp = new WorkoutPlan { TrainerId = trainer ?? t2, ClientId = client, Title = s.Plan, IsActive = true, StartDate = today.AddDays(-10), EndDate = today.AddDays(20) };
                wp.Items.Add(new WorkoutPlanItem { DayOfWeek = today.DayOfWeek, ExerciseName = s.Exercise, DurationMinutes = 30 });
                var dp = new DietPlan { TrainerId = trainer ?? t2, ClientId = client, Title = s.Plan, DailyCalorieTarget = 2000, IsActive = true, StartDate = today.AddDays(-10), EndDate = today.AddDays(20) };
                dp.Items.Add(new DietPlanItem { MealType = MealType.Lunch, Description = s.Meal, Calories = 600 });
                var wl = new WorkoutLog { ClientId = client, ExerciseName = s.Exercise, LogDate = today.AddDays(-1), DurationMinutes = 30, CaloriesBurned = 200, NotesEnc = enc.Encrypt(s.Note) };
                var ml = new MealLog { ClientId = client, MealType = MealType.Lunch, Description = s.Meal, LogDate = today.AddDays(-1), Calories = 500 };
                var hm = new HealthMeasurement
                {
                    ClientId = client, MeasuredOn = today.AddDays(-1), WeightKg = decimal.Parse(s.Weight, System.Globalization.CultureInfo.InvariantCulture), HeightCm = 175m,
                    BloodPressureEnc = enc.Encrypt(s.Bp), HeartRateEnc = enc.Encrypt("66")
                };
                db.AddRange(wp, dp, wl, ml, hm);
                db.Feedbacks.Add(new Feedback { TrainerId = trainer ?? t2, ClientId = client, MessageEnc = enc.Encrypt(s.Feedback)!, CreatedAt = DateTime.UtcNow.AddHours(-3) });
                db.Notifications.Add(new Notification { UserId = client, Type = NotificationType.Alert, Message = s.Alert, CreatedAt = DateTime.UtcNow.AddHours(-2) });
                db.Appointments.Add(new Appointment
                {
                    ClientId = client, ProviderId = trainer ?? t2, ReasonEnc = enc.Encrypt(s.Reason)!, Status = AppointmentStatus.Pending,
                    StartUtc = DateTime.UtcNow.AddDays(3), EndUtc = DateTime.UtcNow.AddDays(3).AddHours(1)
                });
                await db.SaveChangesAsync();
                ids[$"wp{key}"] = wp.Id; ids[$"dp{key}"] = dp.Id; ids[$"wl{key}"] = wl.Id; ids[$"ml{key}"] = ml.Id; ids[$"hm{key}"] = hm.Id;
            }
        }

        return new World { F = f, Admin = admin, T = t, T2 = t2, A = a, B = b, C = c, SA = sa, SB = sb, SC = sc, Ids = ids };
    }

    private static HttpClient As(HealthTrackFactory f, string userId, string role)
    {
        var http = f.CreateTestClient(role);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    // Every GET route of the areas under test (the ids come from the world).
    private static IEnumerable<string> Routes(World w)
    {
        string[] fixedRoutes =
        [
            "/Dashboard/Client", "/Dashboard/Trainer", "/Trainer/Dashboard", "/Dashboard/Admin", "/Admin/Users", "/Admin/Users?search=Sentinel&role=Client", "/Admin/Users/Create",
            "/WorkoutLogs", "/WorkoutLogs/Create", "/MealLogs", "/MealLogs/Create", "/Measurements", "/Measurements/Create",
            "/WorkoutPlans", "/WorkoutPlans/Create", "/DietPlans", "/DietPlans/Create", "/Appointments", "/Notifications",
            "/Progress", "/Progress/WeightData?days=30", "/Progress/WeeklyCaloriesData", "/Progress/DailyCaloriesData",
            "/Reports", "/Reports/Routines", "/Reports/Engagement", "/Manage"
        ];
        foreach (var route in fixedRoutes) yield return route;

        foreach (var key in new[] { "A", "B", "C" })
        {
            var client = key switch { "A" => w.A, "B" => w.B, _ => w.C };
            yield return $"/Trainer/Client/{client}";
            yield return $"/Trainer/Client/{client}/WeightData?days=30";
            yield return $"/Trainer/Client/{client}/WeeklyCaloriesData";
            yield return $"/Trainer/Client/{client}/DailyCaloriesData";
            yield return $"/WorkoutPlans/Details/{w.Ids[$"wp{key}"]}";
            yield return $"/DietPlans/Details/{w.Ids[$"dp{key}"]}";
            yield return $"/WorkoutLogs/Edit/{w.Ids[$"wl{key}"]}";
            yield return $"/MealLogs/Edit/{w.Ids[$"ml{key}"]}";
            yield return $"/Measurements/Edit/{w.Ids[$"hm{key}"]}";
        }
    }

    // Forbid goes through the cookie scheme: 302 to /Error/AccessDenied, which renders the 403 page.
    private static async Task<bool> IsDeniedAsync(HealthTrackFactory f, HttpResponseMessage first)
    {
        if (first.StatusCode != HttpStatusCode.Redirect || first.Headers.Location!.AbsolutePath != "/Error/AccessDenied") return false;
        using var plain = f.CreateTestClient();
        return (await plain.GetAsync(first.Headers.Location)).StatusCode == HttpStatusCode.Forbidden;
    }

    // ---- the sweep ----

    [TestMethod]
    public async Task EveryRoute_ForEveryCaller_NeverShowsDataTheCallerMayNotSee()
    {
        using var w = await BuildAsync();
        var callers = new (string Name, HttpClient Http, IEnumerable<string> Forbidden)[]
        {
            // BR-08: an Administrator may see account details (names) but never any individual record.
            ("Administrator", As(w.F, w.Admin, AppRoles.Administrator), [.. w.SA.Private, .. w.SB.Private, .. w.SC.Private]),
            // BR-03: Trainer T sees Client A only.
            ("Trainer T", As(w.F, w.T, AppRoles.Trainer), [.. w.SB.All, .. w.SC.All]),
            // BR-02: a Client sees their own data only.
            ("Client A", As(w.F, w.A, AppRoles.Client), [.. w.SB.All, .. w.SC.All]),
            ("Client B", As(w.F, w.B, AppRoles.Client), [.. w.SA.All, .. w.SC.All])
        };
        var violations = new List<string>();
        var checkedPages = 0;

        foreach (var (name, http, forbidden) in callers)
        {
            using (http)
            {
                foreach (var route in Routes(w))
                {
                    var response = await http.GetAsync(route);
                    if (response.StatusCode != HttpStatusCode.OK)
                    {
                        // Redirects (login, access denied), 400, 403 and 404 carry no data; make sure a denial body is empty of sentinels too.
                        var denied = await response.Content.ReadAsStringAsync();
                        violations.AddRange(forbidden.Where(denied.Contains).Select(s => $"{name} {route}: {(int)response.StatusCode} body contains {s}"));
                        continue;
                    }

                    checkedPages++;
                    var html = await response.Content.ReadAsStringAsync();
                    // Reports show aggregated exercise names by design (REQ-FUNC-7.5); every other sentinel is still forbidden there.
                    var skipExercise = route.StartsWith("/Reports", StringComparison.Ordinal);
                    violations.AddRange(forbidden
                        .Where(s => !(skipExercise && s.StartsWith("SENTINEL-WORKOUT", StringComparison.Ordinal)))
                        .Where(html.Contains)
                        .Select(s => $"{name} {route}: contains {s}"));
                }
            }
        }

        Assert.IsGreaterThan(40, checkedPages, "The sweep should have opened many pages.");
        Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));
    }

    // The positive control: the sweep can see a sentinel when the caller is allowed it, so it is not blind.
    [TestMethod]
    public async Task TheSweepCanSeeSentinels_ForTheirOwner()
    {
        using var w = await BuildAsync();
        using var clientA = As(w.F, w.A, AppRoles.Client);
        using var trainerT = As(w.F, w.T, AppRoles.Trainer);

        // One after another: parallel page loads by one user would race to create the same reminder rows.
        var own = new System.Text.StringBuilder();
        foreach (var route in new[] { "/WorkoutLogs", "/MealLogs", "/Measurements", "/Appointments", "/Notifications" })
        {
            own.Append(await (await clientA.GetAsync(route)).Content.ReadAsStringAsync());
        }
        var detail = await (await trainerT.GetAsync($"/Trainer/Client/{w.A}")).Content.ReadAsStringAsync();

        var ownText = own.ToString();
        foreach (var s in new[] { w.SA.Exercise, w.SA.Meal, w.SA.Weight, w.SA.Alert })
        {
            Assert.Contains(s, ownText);
        }

        // The appointment reason is shown to the provider (decrypted), not on the Client's own list.
        Assert.DoesNotContain(w.SA.Reason, ownText);
        Assert.Contains(w.SA.Reason, await (await trainerT.GetAsync("/Appointments")).Content.ReadAsStringAsync());
        foreach (var s in new[] { w.SA.Exercise, w.SA.Note, w.SA.Bp, w.SA.Feedback, w.SA.Meal })
        {
            Assert.Contains(s, detail);
        }
    }

    [TestMethod]
    public async Task PersonalDataRoutes_AreRefusedWithTheUniform403_WhenTheCallerIsNotTheOwner()
    {
        using var w = await BuildAsync();
        var mustDeny = new (string Caller, HttpClient Http, string[] Urls)[]
        {
            ("Trainer T", As(w.F, w.T, AppRoles.Trainer), [
                $"/Trainer/Client/{w.B}", $"/Trainer/Client/{w.C}", $"/Trainer/Client/{w.B}/WeightData", $"/Trainer/Client/{w.C}/DailyCaloriesData",
                $"/WorkoutPlans/Details/{w.Ids["wpB"]}", $"/DietPlans/Details/{w.Ids["dpB"]}", "/Trainer/Client/no-such-user"]),
            ("Client A", As(w.F, w.A, AppRoles.Client), [
                $"/WorkoutPlans/Details/{w.Ids["wpB"]}", $"/DietPlans/Details/{w.Ids["dpB"]}", $"/WorkoutLogs/Edit/{w.Ids["wlB"]}",
                $"/MealLogs/Edit/{w.Ids["mlB"]}", $"/Measurements/Edit/{w.Ids["hmB"]}", $"/Trainer/Client/{w.A}", "/Dashboard/Trainer", "/Dashboard/Admin"]),
            ("Administrator", As(w.F, w.Admin, AppRoles.Administrator), [
                "/Dashboard/Client", "/Dashboard/Trainer", "/WorkoutLogs", "/MealLogs", "/Measurements", "/WorkoutPlans", "/DietPlans", "/Appointments", "/Progress",
                "/Progress/WeightData", $"/Trainer/Client/{w.A}", $"/Trainer/Client/{w.A}/WeightData", $"/WorkoutPlans/Details/{w.Ids["wpA"]}",
                $"/WorkoutLogs/Edit/{w.Ids["wlA"]}"])
        };

        foreach (var (caller, http, urls) in mustDeny)
        {
            using (http)
            {
                foreach (var url in urls)
                {
                    Assert.IsTrue(await IsDeniedAsync(w.F, await http.GetAsync(url)), $"{caller} on {url} was not refused with the 403 page.");
                }
            }
        }
    }

    // The activity log shows who did what and when, never the Detail text, so a message body in Detail cannot leak.
    [TestMethod]
    public async Task AdminDashboard_NeverShowsAuditDetail_EvenIfItHoldsAMessageBody()
    {
        using var w = await BuildAsync();
        using (var scope = w.F.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AuditLogs.Add(new AuditLog { UserId = w.T, Action = "TrainerSentFeedback", Detail = "SENTINEL-DETAIL-BODY-LEAK", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        using var admin = As(w.F, w.Admin, AppRoles.Administrator);
        var html = await (await admin.GetAsync("/Dashboard/Admin")).Content.ReadAsStringAsync();

        Assert.Contains("Recent activity", html);
        Assert.DoesNotContain("SENTINEL-DETAIL-BODY-LEAK", html);
        Assert.DoesNotContain("<table", html);
    }

    // ---- POST actions ----

    private static IEnumerable<MethodInfo> PostActions() =>
        typeof(Program).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<HttpPostAttribute>().Any() && m.GetCustomAttribute<NonActionAttribute>() is null);

    // Anonymous POSTs are only the sign-in flow. Every other POST needs a role.
    private static readonly string[] AnonymousPostAllowList = ["AccountController.Register", "AccountController.Login", "AccountController.Logout"];

    [TestMethod]
    public void EveryPostAction_RequiresAuthorization_ExceptTheSignInFlow()
    {
        var actions = PostActions().ToList();
        Assert.IsGreaterThan(20, actions.Count, "The scan should find the application's POST actions.");

        var problems = new List<string>();
        foreach (var action in actions)
        {
            var type = action.DeclaringType!;
            var name = $"{type.Name}.{action.Name}";
            var anonymous = type.GetCustomAttributes<AllowAnonymousAttribute>(true).Any() || action.GetCustomAttributes<AllowAnonymousAttribute>(true).Any();
            var authorized = type.GetCustomAttributes<AuthorizeAttribute>(true).Any() || action.GetCustomAttributes<AuthorizeAttribute>(true).Any();

            if (anonymous && !AnonymousPostAllowList.Contains(name)) problems.Add($"{name} is anonymous and not on the allow-list");
            if (!anonymous && !authorized) problems.Add($"{name} has no authorization");
            if (action.GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>() is not null || type.GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>() is not null)
                problems.Add($"{name} ignores the anti-forgery token");
        }

        Assert.IsEmpty(problems, string.Join("; ", problems));
    }

    [TestMethod]
    public void TheGlobalAntiforgeryFilter_CoversEveryUnsafeRequest()
    {
        using var factory = new HealthTrackFactory();

        var filters = factory.Services.GetRequiredService<IOptions<MvcOptions>>().Value.Filters;

        Assert.IsTrue(filters.Any(f => f is AutoValidateAntiforgeryTokenAttribute), "The global AutoValidateAntiforgeryToken filter is not registered.");
    }
}
