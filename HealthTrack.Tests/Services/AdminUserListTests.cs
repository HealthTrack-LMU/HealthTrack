using System.Reflection;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.ViewModels;

namespace HealthTrack.Tests.Services;

/// <summary>REQ-FUNC-4.4, REQ-NF-PERF-1.2, BR-08: the searchable, filterable, paged user list.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AdminUserListTests : AdminUserServiceTestBase
{
    // 25 users: 15 Clients, 6 Trainers, 4 Administrators.
    private void Seed25()
    {
        for (var i = 1; i <= 15; i++) AddUser($"Client {i:00}", AppRoles.Client, email: $"client{i:00}@mail.test");
        for (var i = 1; i <= 6; i++) AddUser($"Trainer {i:00}", AppRoles.Trainer, specialty: "Yoga");
        for (var i = 1; i <= 4; i++) AddUser($"Admin {i:00}", AppRoles.Administrator);
    }

    [TestMethod]
    public async Task Page2_FilteredByClient_ShowsOnlyClientRowsOfThatPage()
    {
        Seed25();
        using var db = Context();

        var page = await Service(db).GetPageAsync(null, AppRoles.Client, null, 2);

        Assert.AreEqual(2, page.Page);
        Assert.AreEqual(2, page.Pages);
        Assert.AreEqual(15, page.Total);
        Assert.HasCount(5, page.Items);
        Assert.IsTrue(page.Items.All(r => r.Role == AppRoles.Client));
        CollectionAssert.AreEqual(new[] { "Client 11", "Client 12", "Client 13", "Client 14", "Client 15" }, page.Items.Select(r => r.FullName).ToArray());
    }

    [TestMethod]
    public async Task Page1_HasTenRows_OrderedByFullName()
    {
        Seed25();
        using var db = Context();

        var page = await Service(db).GetPageAsync(null, null, null, 1);

        Assert.HasCount(10, page.Items);
        Assert.AreEqual(25, page.Total);
        Assert.AreEqual(3, page.Pages);
        var names = page.Items.Select(r => r.FullName).ToList();
        CollectionAssert.AreEqual(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(), names);
    }

    [TestMethod]
    public async Task SameName_IsOrderedByIdSoPagesNeverOverlap()
    {
        for (var i = 0; i < 12; i++) AddUser("Same Name", AppRoles.Client);
        using var db = Context();

        var first = await Service(db).GetPageAsync(null, null, null, 1);
        var second = await Service(db).GetPageAsync(null, null, null, 2);

        CollectionAssert.AreEqual(first.Items.Select(r => r.Id).OrderBy(i => i, StringComparer.Ordinal).ToList(), first.Items.Select(r => r.Id).ToList());
        Assert.HasCount(0, first.Items.Select(r => r.Id).Intersect(second.Items.Select(r => r.Id)).ToList());
        Assert.HasCount(2, second.Items);
    }

    [TestMethod]
    public async Task Search_MatchesNameOrEmail_CaseInsensitive_AsContains()
    {
        AddUser("Kavindu Perera", AppRoles.Client, email: "kp@alpha.test");
        AddUser("Nadeesha Silva", AppRoles.Client, email: "ns@kavi-mail.test");
        AddUser("Ruwan Fernando", AppRoles.Client, email: "rf@other.test");
        using var db = Context();

        var byName = await Service(db).GetPageAsync("AVIND", null, null, 1);
        var byEmail = await Service(db).GetPageAsync("KAVI-mail", null, null, 1);
        var both = await Service(db).GetPageAsync("kavi", null, null, 1);

        CollectionAssert.AreEqual(new[] { "Kavindu Perera" }, byName.Items.Select(r => r.FullName).ToArray());
        CollectionAssert.AreEqual(new[] { "Nadeesha Silva" }, byEmail.Items.Select(r => r.FullName).ToArray());
        Assert.AreEqual(2, both.Total);
    }

    [TestMethod]
    public async Task Search_TreatsPercentAndQuotesAsPlainText()
    {
        AddUser("Plain Person", AppRoles.Client);
        using var db = Context();

        var percent = await Service(db).GetPageAsync("100%", null, null, 1);
        var quote = await Service(db).GetPageAsync("' OR 1=1 --", null, null, 1);

        Assert.AreEqual(0, percent.Total);
        Assert.AreEqual(0, quote.Total);
    }

    [TestMethod]
    public async Task StatusFilter_And_CombinedFilters()
    {
        AddUser("Active Client", AppRoles.Client);
        AddUser("Gone Client", AppRoles.Client, active: false);
        AddUser("Gone Trainer", AppRoles.Trainer, active: false);
        using var db = Context();

        var deactivated = await Service(db).GetPageAsync(null, null, "Deactivated", 1);
        var active = await Service(db).GetPageAsync(null, null, "active", 1);
        var combined = await Service(db).GetPageAsync("gone", AppRoles.Client, "Deactivated", 1);

        Assert.AreEqual(2, deactivated.Total);
        Assert.IsTrue(deactivated.Items.All(r => !r.IsActive));
        Assert.AreEqual(1, active.Total);
        CollectionAssert.AreEqual(new[] { "Gone Client" }, combined.Items.Select(r => r.FullName).ToArray());
    }

    // BR-09 wording: the filter says "Deactivated". The old "Inactive" value is still understood, so old links keep working.
    [TestMethod]
    public async Task StatusFilter_StillAcceptsTheOldInactiveValue_AsDeactivated()
    {
        AddUser("Active Client", AppRoles.Client);
        AddUser("Gone Client", AppRoles.Client, active: false);
        using var db = Context();

        var legacy = await Service(db).GetPageAsync(null, null, "Inactive", 1);
        var normalized = AdminUserService.NormalizeFilters(null, null, "inactive");

        Assert.AreEqual(1, legacy.Total);
        Assert.IsFalse(legacy.Items.Single().IsActive);
        Assert.AreEqual("Deactivated", normalized.Status);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-7)]
    [DataRow(int.MinValue)]
    public async Task PageBelowOne_IsClampedToOne(int requested)
    {
        Seed25();
        using var db = Context();

        var page = await Service(db).GetPageAsync(null, null, null, requested);

        Assert.AreEqual(1, page.Page);
        Assert.HasCount(10, page.Items);
    }

    [TestMethod]
    public async Task PageBeyondLast_IsClampedToLast()
    {
        Seed25();
        using var db = Context();

        var page = await Service(db).GetPageAsync(null, null, null, 999);

        Assert.AreEqual(3, page.Page);
        Assert.HasCount(5, page.Items);
    }

    [TestMethod]
    [DataRow("Superuser", "Banned")]
    [DataRow("<script>", "")]
    [DataRow("", "zzz")]
    public async Task InvalidRoleOrStatus_IsIgnored_NoThrow(string role, string status)
    {
        Seed25();
        using var db = Context();

        var page = await Service(db).GetPageAsync(null, role, status, 1);

        Assert.AreEqual(25, page.Total);
    }

    [TestMethod]
    public async Task EmptyResult_HasOnePage_NoRows()
    {
        using var db = Context();

        var page = await Service(db).GetPageAsync("nobody", null, null, 3);

        Assert.AreEqual(1, page.Page);
        Assert.AreEqual(1, page.Pages);
        Assert.AreEqual(0, page.Total);
        Assert.HasCount(0, page.Items);
    }

    [TestMethod]
    public async Task Rows_CarryAccountDetails_TrainerNameForClients_SpecialtyForTrainers()
    {
        var trainer = AddUser("Sarah Mitchell", AppRoles.Trainer, specialty: "Strength");
        AddUser("Kavindu Perera", AppRoles.Client, trainerId: trainer);
        AddUser("Free Client", AppRoles.Client);
        using var db = Context();

        var rows = (await Service(db).GetPageAsync(null, null, null, 1)).Items.ToDictionary(r => r.FullName);

        Assert.AreEqual("Sarah Mitchell", rows["Kavindu Perera"].TrainerName);
        Assert.IsNull(rows["Free Client"].TrainerName);
        Assert.AreEqual("Strength", rows["Sarah Mitchell"].Specialty);
        Assert.AreEqual(1, rows["Sarah Mitchell"].AssignedClientCount);
    }

    // REQ-NF-PERF-1.2: one count, one ordered Skip/Take page, only the columns the table shows.
    [TestMethod]
    public async Task GetPage_SendsOneCountAndOneOffsetFetchQuery_WithNoWideColumns()
    {
        Seed25();

        var sql = await CaptureSqlAsync(async db => await Service(db).GetPageAsync("client", AppRoles.Client, "Active", 2));

        Assert.HasCount(2, sql, string.Join("\n---\n", sql));
        // One command is the total count (no OFFSET); the other is the page itself.
        var countQuery = sql.Single(s => !s.Contains("OFFSET"));
        Assert.Contains("COUNT(", countQuery);
        var pageQuery = sql.Single(s => s.Contains("OFFSET"));
        Assert.Contains("OFFSET", pageQuery);
        Assert.Contains("FETCH NEXT", pageQuery);
        Assert.Contains("ORDER BY", pageQuery);
        foreach (var wide in new[] { "PasswordHash", "SecurityStamp", "ConcurrencyStamp", "PhoneNumber", "NormalizedEmail" })
        {
            Assert.DoesNotContain(wide, pageQuery, $"The page query read {wide}.");
        }
    }

    // BR-08: the list never touches the health tables.
    [TestMethod]
    public async Task GetPage_NeverQueriesWorkoutMealOrMeasurementTables()
    {
        Seed25();

        var sql = await CaptureSqlAsync(async db => await Service(db).GetListAsync(null, null, null, 1, "me"));

        var all = string.Join("\n", sql);
        foreach (var table in new[] { "WorkoutLogs", "MealLogs", "HealthMeasurements", "NotesEnc", "BloodPressureEnc", "HeartRateEnc" })
        {
            Assert.DoesNotContain(table, all, $"The user list touched {table} (BR-08).");
        }
    }

    [TestMethod]
    public void AdminUserRow_ExposesAccountDetailsOnly()
    {
        var names = typeof(AdminUserRow).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).ToList();

        CollectionAssert.AreEquivalent(
            new[] { "Id", "FullName", "Email", "Role", "IsActive", "Specialty", "TrainerName", "LastLoginAt", "AssignedClientCount" },
            names);
    }

    [TestMethod]
    public async Task UnassignedClients_ListsOnlyActiveClientsWithoutATrainer()
    {
        var trainer = AddUser("Tess Trainer", AppRoles.Trainer);
        AddUser("Free A", AppRoles.Client);
        AddUser("Free B", AppRoles.Client);
        AddUser("Assigned", AppRoles.Client, trainerId: trainer);
        AddUser("Inactive Free", AppRoles.Client, active: false);
        AddUser("Free Trainer", AppRoles.Trainer);
        AddUser("Free Admin", AppRoles.Administrator);
        using var db = Context();

        var unassigned = await Service(db).GetUnassignedClientsAsync();

        CollectionAssert.AreEqual(new[] { "Free A", "Free B" }, unassigned.Items.Select(r => r.FullName).ToArray());
        Assert.AreEqual(2, unassigned.Total);
    }

    [TestMethod]
    public async Task UnassignedClients_IsCappedAtTen_ButShowsTheTotal()
    {
        for (var i = 1; i <= 12; i++) AddUser($"Free {i:00}", AppRoles.Client);
        using var db = Context();

        var unassigned = await Service(db).GetUnassignedClientsAsync();

        Assert.HasCount(10, unassigned.Items);
        Assert.AreEqual(12, unassigned.Total);
    }

    [TestMethod]
    public async Task ActiveTrainers_ListsActiveTrainersOnly()
    {
        AddUser("Active Coach", AppRoles.Trainer);
        AddUser("Retired Coach", AppRoles.Trainer, active: false);
        AddUser("Some Client", AppRoles.Client);
        using var db = Context();

        var trainers = await Service(db).GetActiveTrainersAsync();

        CollectionAssert.AreEqual(new[] { "Active Coach" }, trainers.Select(t => t.FullName).ToArray());
    }
}
