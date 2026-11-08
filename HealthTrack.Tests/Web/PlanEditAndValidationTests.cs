using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// Component 5, plans (REQ-FUNC-5.1 to 5.4, 5.9, REQ-NF-SEC-3.4):
// editing updates items in place (logs keep their link), archived plans are read-only,
// and the server rejects bad dates, titles, undefined enum values and exercises without reps or minutes.
[TestClass]
[TestCategory("Database")]
public sealed class PlanEditAndValidationTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);

    private sealed class World : IDisposable
    {
        public HealthTrackFactory F { get; } = new();
        public string Client { get; private set; } = "";
        public string Trainer { get; private set; } = "";
        public string Stranger { get; private set; } = "";   // a second trainer

        public static async Task<World> CreateAsync()
        {
            var w = new World();
            w.Client = await w.F.CreateUserAsync("pe-client@test.local", "Str0ng!Pass", AppRoles.Client);
            w.Trainer = await w.F.CreateUserAsync("pe-trainer@test.local", "Str0ng!Pass", AppRoles.Trainer);
            w.Stranger = await w.F.CreateUserAsync("pe-other@test.local", "Str0ng!Pass", AppRoles.Trainer);
            await w.RunAsync(db => db.Users.Where(u => u.Id == w.Client)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.TrainerId, w.Trainer)));
            return w;
        }

        public HttpClient As(string role, string userId)
        {
            var http = F.CreateTestClient(role);
            http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
            return http;
        }

        public async Task<T> RunAsync<T>(Func<ApplicationDbContext, Task<T>> query)
        {
            using var scope = F.Services.CreateScope();
            return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
        }

        public async Task<AdherenceResult> AdherenceAsync()
        {
            using var scope = F.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ProgressService>()
                .GetAdherenceAsync(Client, Today.AddDays(-7), Today);
        }

        public void Dispose() => F.Dispose();
    }

    // ---- seed helpers ----

    // Active workout plan covering today with one item planned for today's weekday.
    private static Task<(int PlanId, int ItemId)> SeedWorkoutAsync(World w, string title = "Legs", bool active = true) =>
        w.RunAsync(async db =>
        {
            var plan = new WorkoutPlan
            {
                TrainerId = w.Trainer, ClientId = w.Client, Title = title, IsActive = active,
                StartDate = Today.AddDays(-7), EndDate = Today.AddDays(7),
                Items = [new WorkoutPlanItem { DayOfWeek = Today.DayOfWeek, ExerciseName = "Squats", Sets = 3, Reps = 10 }]
            };
            db.WorkoutPlans.Add(plan);
            await db.SaveChangesAsync();
            return (plan.Id, plan.Items.Single().Id);
        });

    private static Task<(int PlanId, int ItemId)> SeedDietAsync(World w, string title = "Cut", bool active = true) =>
        w.RunAsync(async db =>
        {
            var plan = new DietPlan
            {
                TrainerId = w.Trainer, ClientId = w.Client, Title = title, IsActive = active, DailyCalorieTarget = 2000,
                StartDate = Today.AddDays(-7), EndDate = Today.AddDays(7),
                Items = [new DietPlanItem { MealType = MealType.Breakfast, Description = "Oats", Calories = 300 }]
            };
            db.DietPlans.Add(plan);
            await db.SaveChangesAsync();
            return (plan.Id, plan.Items.Single().Id);
        });

    private static Task SeedWorkoutLogAsync(World w, int itemId) =>
        w.RunAsync(async db =>
        {
            db.WorkoutLogs.Add(new WorkoutLog
            {
                ClientId = w.Client, LogDate = Today, ExerciseName = "Squats", DurationMinutes = 30,
                CaloriesBurned = 100, WorkoutPlanItemId = itemId
            });
            return await db.SaveChangesAsync();
        });

    private static Task SeedMealLogAsync(World w, int itemId) =>
        w.RunAsync(async db =>
        {
            db.MealLogs.Add(new MealLog
            {
                ClientId = w.Client, LogDate = Today, Description = "Oats", Calories = 300, DietPlanItemId = itemId
            });
            return await db.SaveChangesAsync();
        });

    // ---- form helpers ----

    private static string D(DateOnly d) => d.ToString("yyyy-MM-dd");

    private static List<KeyValuePair<string, string>> WorkoutHeader(string client, string title = "Legs") =>
    [
        new("ClientId", client), new("Title", title), new("StartDate", D(Today.AddDays(-7))), new("EndDate", D(Today.AddDays(7)))
    ];

    // One workout row. id empty = new row.
    private static IEnumerable<KeyValuePair<string, string>> WorkoutRow(int i, string? id, string name = "Squats", string? sets = "3",
        string? reps = "10", string? minutes = null, string day = "Monday")
    {
        if (id is not null) yield return new($"Items[{i}].Id", id);
        yield return new($"Items[{i}].DayOfWeek", day);
        yield return new($"Items[{i}].ExerciseName", name);
        if (sets is not null) yield return new($"Items[{i}].Sets", sets);
        if (reps is not null) yield return new($"Items[{i}].Reps", reps);
        if (minutes is not null) yield return new($"Items[{i}].DurationMinutes", minutes);
    }

    private static List<KeyValuePair<string, string>> DietHeader(string client, string title = "Cut", string target = "2000") =>
    [
        new("ClientId", client), new("Title", title), new("DailyCalorieTarget", target),
        new("StartDate", D(Today.AddDays(-7))), new("EndDate", D(Today.AddDays(7)))
    ];

    private static IEnumerable<KeyValuePair<string, string>> DietRow(int i, string? id, string desc = "Oats", string meal = "Breakfast")
    {
        if (id is not null) yield return new($"Items[{i}].Id", id);
        yield return new($"Items[{i}].MealType", meal);
        yield return new($"Items[{i}].Description", desc);
        yield return new($"Items[{i}].Calories", "300");
    }

    private static List<KeyValuePair<string, string>> Form(List<KeyValuePair<string, string>> header, params IEnumerable<KeyValuePair<string, string>>[] rows)
    {
        var all = new List<KeyValuePair<string, string>>(header);
        foreach (var r in rows) all.AddRange(r);
        return all;
    }

    private static Task<HttpResponseMessage> Post(HttpClient http, string controller, string action, List<KeyValuePair<string, string>> form) =>
        FormHelper.PostFormAsync(http, $"/{controller}/Create", $"/{controller}/{action}", form);

    private static void AssertDenied(HttpResponseMessage r)
    {
        Assert.AreEqual(HttpStatusCode.Redirect, r.StatusCode);
        StringAssert.EndsWith(r.Headers.Location!.OriginalString.Split('?')[0], "/Error/AccessDenied");
    }

    private static async Task<bool> HasMessageAsync(HttpResponseMessage r, string text) =>
        WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()).Contains(text);

    // ================= A. Edit updates items in place =================

    [TestMethod]
    public async Task GivenLoggedWorkoutItem_WhenPlanIsEdited_ThenItemIdLogLinkAndAdherenceAreUnchanged()
    {
        using var w = await World.CreateAsync();
        var (planId, itemId) = await SeedWorkoutAsync(w);
        await SeedWorkoutLogAsync(w, itemId);
        var before = await w.AdherenceAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var response = await Post(http, "WorkoutPlans", $"Edit/{planId}",
            Form(WorkoutHeader(w.Client, "Legs v2"), WorkoutRow(0, itemId.ToString(), sets: "5", day: Today.DayOfWeek.ToString())));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var items = await w.RunAsync(db => db.WorkoutPlanItems.Where(i => i.WorkoutPlanId == planId).ToListAsync());
        Assert.AreEqual(itemId, items.Single().Id);
        Assert.AreEqual(5, items.Single().Sets);
        Assert.AreEqual("Legs v2", await w.RunAsync(db => db.WorkoutPlans.Where(p => p.Id == planId).Select(p => p.Title).SingleAsync()));
        Assert.AreEqual(itemId, await w.RunAsync(db => db.WorkoutLogs.Where(l => l.ClientId == w.Client).Select(l => l.WorkoutPlanItemId).SingleAsync()));
        var after = await w.AdherenceAsync();
        Assert.AreEqual(before.Scheduled, after.Scheduled);
        Assert.AreEqual(before.Done, after.Done);
        Assert.AreEqual(before.Percentage, after.Percentage);
        Assert.IsGreaterThan(0, after.Done);
    }

    [TestMethod]
    public async Task GivenLoggedWorkoutItem_WhenItsRowIsRemoved_ThenTheLogStaysWithANullLink()
    {
        using var w = await World.CreateAsync();
        var (planId, itemId) = await SeedWorkoutAsync(w);
        await SeedWorkoutLogAsync(w, itemId);
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        await Post(http, "WorkoutPlans", $"Edit/{planId}", Form(WorkoutHeader(w.Client), WorkoutRow(0, null, name: "Lunges")));

        Assert.AreEqual(0, await w.RunAsync(db => db.WorkoutPlanItems.CountAsync(i => i.Id == itemId)));
        Assert.IsNull(await w.RunAsync(db => db.WorkoutLogs.Where(l => l.ClientId == w.Client).Select(l => l.WorkoutPlanItemId).SingleAsync()));
        Assert.AreEqual(1, await w.RunAsync(db => db.WorkoutPlanItems.CountAsync(i => i.WorkoutPlanId == planId && i.ExerciseName == "Lunges")));
    }

    [TestMethod]
    public async Task GivenAWorkoutPlan_WhenARowIsAdded_ThenTheNewItemExistsAndTheOldOneIsKept()
    {
        using var w = await World.CreateAsync();
        var (planId, itemId) = await SeedWorkoutAsync(w);
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        await Post(http, "WorkoutPlans", $"Edit/{planId}",
            Form(WorkoutHeader(w.Client), WorkoutRow(0, itemId.ToString()), WorkoutRow(1, null, name: "Lunges")));

        var items = await w.RunAsync(db => db.WorkoutPlanItems.Where(i => i.WorkoutPlanId == planId).ToListAsync());
        Assert.HasCount(2, items);
        Assert.IsTrue(items.Any(i => i.Id == itemId));
        Assert.IsTrue(items.Any(i => i.ExerciseName == "Lunges"));
    }

    [TestMethod]
    public async Task GivenAnotherPlansItemId_WhenPostedOnEdit_ThenItIsIgnoredAndThatItemIsUnchanged()
    {
        using var w = await World.CreateAsync();
        var (planId, itemId) = await SeedWorkoutAsync(w, "A");
        var (otherPlan, otherItem) = await SeedWorkoutAsync(w, "B");
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        // Row 0 keeps the item of plan A; row 1 claims plan B's item id; row 2 repeats row 0's id.
        await Post(http, "WorkoutPlans", $"Edit/{planId}", Form(WorkoutHeader(w.Client, "A"),
            WorkoutRow(0, itemId.ToString()), WorkoutRow(1, otherItem.ToString(), name: "Hijack"),
            WorkoutRow(2, itemId.ToString(), name: "Repeat")));

        var other = await w.RunAsync(db => db.WorkoutPlanItems.AsNoTracking().SingleAsync(i => i.Id == otherItem));
        Assert.AreEqual(otherPlan, other.WorkoutPlanId);
        Assert.AreEqual("Squats", other.ExerciseName);
        var mine = await w.RunAsync(db => db.WorkoutPlanItems.Where(i => i.WorkoutPlanId == planId).ToListAsync());
        Assert.HasCount(3, mine);   // the kept item plus two new ones
        Assert.AreEqual(1, mine.Count(i => i.Id == itemId));
        Assert.IsTrue(mine.Any(i => i.ExerciseName == "Hijack" && i.Id != otherItem));
        Assert.IsTrue(mine.Any(i => i.ExerciseName == "Repeat" && i.Id != itemId));
    }

    [TestMethod]
    public async Task GivenLoggedMealItem_WhenDietPlanIsEdited_ThenItemIdAndLogLinkAreUnchanged()
    {
        using var w = await World.CreateAsync();
        var (planId, itemId) = await SeedDietAsync(w);
        await SeedMealLogAsync(w, itemId);
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var response = await Post(http, "DietPlans", $"Edit/{planId}",
            Form(DietHeader(w.Client, "Cut v2"), DietRow(0, itemId.ToString(), desc: "Porridge")));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        var item = await w.RunAsync(db => db.DietPlanItems.Where(i => i.DietPlanId == planId).SingleAsync());
        Assert.AreEqual(itemId, item.Id);
        Assert.AreEqual("Porridge", item.Description);
        Assert.AreEqual(itemId, await w.RunAsync(db => db.MealLogs.Where(l => l.ClientId == w.Client).Select(l => l.DietPlanItemId).SingleAsync()));
    }

    [TestMethod]
    public async Task GivenLoggedMealItem_WhenItsRowIsRemovedOrAnotherPlansIdIsPosted_ThenLogGetsNullLinkAndOtherItemIsUntouched()
    {
        using var w = await World.CreateAsync();
        var (planId, itemId) = await SeedDietAsync(w, "A");
        var (_, otherItem) = await SeedDietAsync(w, "B");
        await SeedMealLogAsync(w, itemId);
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        await Post(http, "DietPlans", $"Edit/{planId}",
            Form(DietHeader(w.Client, "A"), DietRow(0, otherItem.ToString(), desc: "Hijack"), DietRow(1, null, desc: "Eggs")));

        Assert.IsNull(await w.RunAsync(db => db.MealLogs.Where(l => l.ClientId == w.Client).Select(l => l.DietPlanItemId).SingleAsync()));
        Assert.AreEqual(0, await w.RunAsync(db => db.DietPlanItems.CountAsync(i => i.Id == itemId)));
        Assert.AreEqual("Oats", await w.RunAsync(db => db.DietPlanItems.Where(i => i.Id == otherItem).Select(i => i.Description).SingleAsync()));
        Assert.AreEqual(2, await w.RunAsync(db => db.DietPlanItems.CountAsync(i => i.DietPlanId == planId)));
    }

    // ================= B. Archived plans are read-only =================

    [TestMethod]
    public async Task GivenArchivedPlans_WhenTrainerOpensOrPostsEdit_ThenAccessDeniedAndNothingChanges()
    {
        using var w = await World.CreateAsync();
        var (workoutId, workoutItem) = await SeedWorkoutAsync(w, "Old", active: false);
        var (dietId, _) = await SeedDietAsync(w, "OldDiet", active: false);
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        AssertDenied(await http.GetAsync($"/WorkoutPlans/Edit/{workoutId}"));
        AssertDenied(await http.GetAsync($"/DietPlans/Edit/{dietId}"));
        AssertDenied(await Post(http, "WorkoutPlans", $"Edit/{workoutId}", Form(WorkoutHeader(w.Client, "New"), WorkoutRow(0, workoutItem.ToString(), name: "Changed"))));
        AssertDenied(await Post(http, "DietPlans", $"Edit/{dietId}", Form(DietHeader(w.Client, "New"), DietRow(0, null, desc: "Changed"))));

        Assert.AreEqual("Old", await w.RunAsync(db => db.WorkoutPlans.Where(p => p.Id == workoutId).Select(p => p.Title).SingleAsync()));
        Assert.AreEqual("Squats", await w.RunAsync(db => db.WorkoutPlanItems.Where(i => i.Id == workoutItem).Select(i => i.ExerciseName).SingleAsync()));
        Assert.AreEqual("OldDiet", await w.RunAsync(db => db.DietPlans.Where(p => p.Id == dietId).Select(p => p.Title).SingleAsync()));
        Assert.AreEqual("Oats", await w.RunAsync(db => db.DietPlanItems.Where(i => i.DietPlanId == dietId).Select(i => i.Description).SingleAsync()));
    }

    [TestMethod]
    public async Task GivenAnArchivedPlan_WhenArchivedAgain_ThenItSucceedsWithOneAuditRow()
    {
        using var w = await World.CreateAsync();
        var (workoutId, _) = await SeedWorkoutAsync(w);
        var (dietId, _) = await SeedDietAsync(w);
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        for (var n = 0; n < 2; n++)
        {
            var a = await Post(http, "WorkoutPlans", $"Archive/{workoutId}", []);
            var b = await Post(http, "DietPlans", $"Archive/{dietId}", []);
            Assert.AreEqual(HttpStatusCode.Redirect, a.StatusCode);
            Assert.AreEqual("/WorkoutPlans", a.Headers.Location!.OriginalString);
            Assert.AreEqual("/DietPlans", b.Headers.Location!.OriginalString);
        }

        Assert.AreEqual(1, await w.RunAsync(db => db.AuditLogs.CountAsync(a => a.Action == "WorkoutPlanArchived")));
        Assert.AreEqual(1, await w.RunAsync(db => db.AuditLogs.CountAsync(a => a.Action == "DietPlanArchived")));
    }

    // ================= C. Defined enum values =================

    [TestMethod]
    public async Task GivenUndefinedDayOrMealType_WhenCreating_ThenInlineErrorAndNothingSaved()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var workout = await Post(http, "WorkoutPlans", "Create", Form(WorkoutHeader(w.Client), WorkoutRow(0, null, day: "99")));
        var diet = await Post(http, "DietPlans", "Create", Form(DietHeader(w.Client), DietRow(0, null, meal: "99")));

        Assert.AreEqual(HttpStatusCode.OK, workout.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, diet.StatusCode);
        StringAssert.Contains(await workout.Content.ReadAsStringAsync(), "data-valmsg-for=\"Items[0].DayOfWeek\"");
        Assert.IsTrue(FormHelper.HasFieldError(await workout.Content.ReadAsStringAsync(), @"Items\[0\]\.DayOfWeek"));
        Assert.IsTrue(FormHelper.HasFieldError(await diet.Content.ReadAsStringAsync(), @"Items\[0\]\.MealType"));
        Assert.AreEqual(0, await w.RunAsync(db => db.WorkoutPlans.CountAsync(p => p.TrainerId == w.Trainer)));
        Assert.AreEqual(0, await w.RunAsync(db => db.DietPlans.CountAsync(p => p.TrainerId == w.Trainer)));
    }

    // ================= D. Reps or duration =================

    [TestMethod]
    public async Task GivenExerciseWithNeitherRepsNorMinutes_WhenCreating_ThenRowErrorAndNothingSaved()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var response = await Post(http, "WorkoutPlans", "Create", Form(WorkoutHeader(w.Client), WorkoutRow(0, null, reps: null)));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(await HasMessageAsync(response, "Enter reps or a duration for this exercise."));
        Assert.AreEqual(0, await w.RunAsync(db => db.WorkoutPlans.CountAsync(p => p.TrainerId == w.Trainer)));
    }

    [TestMethod]
    [DataRow("10", null)]
    [DataRow(null, "20")]
    public async Task GivenExerciseWithOnlyRepsOrOnlyMinutes_WhenCreating_ThenItIsAccepted(string? reps, string? minutes)
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var response = await Post(http, "WorkoutPlans", "Create", Form(WorkoutHeader(w.Client), WorkoutRow(0, null, sets: null, reps: reps, minutes: minutes)));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual(1, await w.RunAsync(db => db.WorkoutPlans.CountAsync(p => p.TrainerId == w.Trainer)));
    }

    // ================= E. Remaining plan rules =================

    [TestMethod]
    public async Task GivenWorkoutEndBeforeStart_WhenCreating_ThenErrorOnEndDate_AndEqualDatesAreAllowed()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);
        var bad = Form([new("ClientId", w.Client), new("Title", "Legs"), new("StartDate", D(Today)), new("EndDate", D(Today.AddDays(-1)))], WorkoutRow(0, null));
        var same = Form([new("ClientId", w.Client), new("Title", "Same"), new("StartDate", D(Today)), new("EndDate", D(Today))], WorkoutRow(0, null));

        var rejected = await Post(http, "WorkoutPlans", "Create", bad);
        var accepted = await Post(http, "WorkoutPlans", "Create", same);

        Assert.AreEqual(HttpStatusCode.OK, rejected.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await rejected.Content.ReadAsStringAsync(), "EndDate"));
        Assert.AreEqual(0, await w.RunAsync(db => db.WorkoutPlans.CountAsync(p => p.Title == "Legs")));
        Assert.AreEqual(HttpStatusCode.Redirect, accepted.StatusCode);
    }

    [TestMethod]
    public async Task GivenWorkoutTitleLength_WhenCreating_ThenOneHundredOneIsRejectedAndOneHundredAllowed()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var tooLong = await Post(http, "WorkoutPlans", "Create", Form(WorkoutHeader(w.Client, new string('x', 101)), WorkoutRow(0, null)));
        var ok = await Post(http, "WorkoutPlans", "Create", Form(WorkoutHeader(w.Client, new string('y', 100)), WorkoutRow(0, null)));

        Assert.AreEqual(HttpStatusCode.OK, tooLong.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await tooLong.Content.ReadAsStringAsync(), "Title"));
        Assert.AreEqual(HttpStatusCode.Redirect, ok.StatusCode);
        Assert.AreEqual(1, await w.RunAsync(db => db.WorkoutPlans.CountAsync(p => p.TrainerId == w.Trainer)));
    }

    [TestMethod]
    public async Task GivenNoItems_WhenCreatingEitherPlan_ThenErrorAndNothingSaved()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var workout = await Post(http, "WorkoutPlans", "Create", WorkoutHeader(w.Client));
        var diet = await Post(http, "DietPlans", "Create", DietHeader(w.Client));

        Assert.IsTrue(await HasMessageAsync(workout, "Add at least one exercise"));
        Assert.IsTrue(await HasMessageAsync(diet, "Add at least one meal"));
        Assert.AreEqual(0, await w.RunAsync(db => db.WorkoutPlans.CountAsync(p => p.TrainerId == w.Trainer)));
        Assert.AreEqual(0, await w.RunAsync(db => db.DietPlans.CountAsync(p => p.TrainerId == w.Trainer)));
    }

    [TestMethod]
    public async Task GivenAPlan_WhenTrainerOpensEdit_ThenTheFormIsPrefilled()
    {
        using var w = await World.CreateAsync();
        var (workoutId, workoutItem) = await SeedWorkoutAsync(w, "Prefill me");
        var (dietId, dietItem) = await SeedDietAsync(w, "Diet prefill");
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var workout = await (await http.GetAsync($"/WorkoutPlans/Edit/{workoutId}")).Content.ReadAsStringAsync();
        var diet = await (await http.GetAsync($"/DietPlans/Edit/{dietId}")).Content.ReadAsStringAsync();

        StringAssert.Contains(workout, "Prefill me");
        StringAssert.Contains(workout, "Squats");
        StringAssert.Contains(workout, $"value=\"{workoutItem}\"");   // the hidden Items[0].Id
        StringAssert.Contains(diet, "Diet prefill");
        StringAssert.Contains(diet, "Oats");
        StringAssert.Contains(diet, $"value=\"{dietItem}\"");
    }

    [TestMethod]
    public async Task GivenTrainerEditsPlans_WhenSaved_ThenClientGetsOneAlertEachAndPostedClientIdIsIgnored()
    {
        using var w = await World.CreateAsync();
        var (workoutId, _) = await SeedWorkoutAsync(w);
        var (dietId, _) = await SeedDietAsync(w);
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        // The posted ClientId is someone else; the plan must stay with its original client.
        await Post(http, "WorkoutPlans", $"Edit/{workoutId}", Form(WorkoutHeader(w.Stranger, "Legs v2"), WorkoutRow(0, null)));
        await Post(http, "DietPlans", $"Edit/{dietId}", Form(DietHeader(w.Stranger, "Cut v2"), DietRow(0, null)));

        Assert.AreEqual(w.Client, await w.RunAsync(db => db.WorkoutPlans.Where(p => p.Id == workoutId).Select(p => p.ClientId).SingleAsync()));
        Assert.AreEqual(w.Client, await w.RunAsync(db => db.DietPlans.Where(p => p.Id == dietId).Select(p => p.ClientId).SingleAsync()));
        var alerts = await w.RunAsync(db => db.Notifications.AsNoTracking().Where(n => n.UserId == w.Client).ToListAsync());
        Assert.AreEqual(1, alerts.Count(a => a.RelatedType == "WorkoutPlan" && a.RelatedId == workoutId));
        Assert.AreEqual(1, alerts.Count(a => a.RelatedType == "DietPlan" && a.RelatedId == dietId));
        Assert.AreEqual(0, await w.RunAsync(db => db.Notifications.CountAsync(n => n.UserId == w.Stranger)));
    }

    [TestMethod]
    public async Task GivenDietEndBeforeStart_WhenCreating_ThenErrorOnEndDate()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);
        var bad = Form([new("ClientId", w.Client), new("Title", "Cut"), new("DailyCalorieTarget", "2000"),
            new("StartDate", D(Today)), new("EndDate", D(Today.AddDays(-1)))], DietRow(0, null));

        var response = await Post(http, "DietPlans", "Create", bad);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "EndDate"));
        Assert.AreEqual(0, await w.RunAsync(db => db.DietPlans.CountAsync(p => p.TrainerId == w.Trainer)));
    }

    [TestMethod]
    public async Task GivenDietTitleLength_WhenCreating_ThenOneHundredOneIsRejectedAndOneHundredAllowed()
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var tooLong = await Post(http, "DietPlans", "Create", Form(DietHeader(w.Client, new string('x', 101)), DietRow(0, null)));
        var ok = await Post(http, "DietPlans", "Create", Form(DietHeader(w.Client, new string('y', 100)), DietRow(0, null)));

        Assert.IsTrue(FormHelper.HasFieldError(await tooLong.Content.ReadAsStringAsync(), "Title"));
        Assert.AreEqual(HttpStatusCode.Redirect, ok.StatusCode);
        Assert.AreEqual(1, await w.RunAsync(db => db.DietPlans.CountAsync(p => p.TrainerId == w.Trainer)));
    }

    [TestMethod]
    [DataRow("500")]
    [DataRow("6000")]
    public async Task GivenCalorieTargetAtTheLimits_WhenCreating_ThenItIsAccepted(string target)
    {
        using var w = await World.CreateAsync();
        using var http = w.As(AppRoles.Trainer, w.Trainer);

        var response = await Post(http, "DietPlans", "Create", Form(DietHeader(w.Client, target: target), DietRow(0, null)));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual(1, await w.RunAsync(db => db.DietPlans.CountAsync(p => p.TrainerId == w.Trainer)));
    }

    [TestMethod]
    public async Task GivenAnotherTrainer_WhenTheyEditOrArchiveADietPlan_ThenAccessDeniedAndPlanUnchanged()
    {
        using var w = await World.CreateAsync();
        var (dietId, _) = await SeedDietAsync(w, "Not yours");
        using var http = w.As(AppRoles.Trainer, w.Stranger);

        AssertDenied(await Post(http, "DietPlans", $"Archive/{dietId}", []));
        AssertDenied(await http.GetAsync($"/DietPlans/Edit/{dietId}"));
        AssertDenied(await Post(http, "DietPlans", $"Edit/{dietId}", Form(DietHeader(w.Client, "Hijack"), DietRow(0, null))));

        Assert.IsTrue(await w.RunAsync(db => db.DietPlans.Where(p => p.Id == dietId).Select(p => p.IsActive).SingleAsync()));
        Assert.AreEqual("Not yours", await w.RunAsync(db => db.DietPlans.Where(p => p.Id == dietId).Select(p => p.Title).SingleAsync()));
    }

    [TestMethod]
    public async Task GivenOwnerTrainerArchivesADietPlan_WhenClientOpensPlans_ThenItIsUnderPastPlansWithoutButtons()
    {
        using var w = await World.CreateAsync();
        var (dietId, _) = await SeedDietAsync(w, "Old diet");
        using (var trainer = w.As(AppRoles.Trainer, w.Trainer))
        {
            var archive = await Post(trainer, "DietPlans", $"Archive/{dietId}", []);
            Assert.AreEqual("/DietPlans", archive.Headers.Location!.OriginalString);
        }
        Assert.IsFalse(await w.RunAsync(db => db.DietPlans.Where(p => p.Id == dietId).Select(p => p.IsActive).SingleAsync()));
        using var client = w.As(AppRoles.Client, w.Client);

        var html = await (await client.GetAsync("/DietPlans")).Content.ReadAsStringAsync();

        StringAssert.Contains(html, "Old diet");
        StringAssert.Contains(html, "Past plans");
        Assert.DoesNotContain("pill-success", html);
        Assert.DoesNotContain($"/DietPlans/Edit/{dietId}", html);
        Assert.DoesNotContain($"/DietPlans/Archive/{dietId}", html);
    }
}
