using System.ComponentModel.DataAnnotations;
using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-5.7, Gherkin:
//   Given a Client enters 6000 calories
//   When the form is submitted
//   Then a validation error is shown and no log is saved
// Also: description is required, date not in the future, and clients only touch their own meal logs.
[TestClass]
[TestCategory("Database")]
public sealed class MealLogTests
{
    // Runs the data annotation rules on a model, the same way MVC does on form submit.
    private static List<ValidationResult> Validate(object model)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
        return results;
    }

    private static bool HasErrorFor(IEnumerable<ValidationResult> results, string member) =>
        results.Any(r => r.MemberNames.Contains(member));

    // A valid meal log to start from. Each test then breaks one field.
    private static MealLogViewModel ValidMeal() =>
        new() { Description = "Oats and banana", Calories = 400 };

    // The first meal type in the enum, so the tests do not depend on its member names.
    private static readonly MealType AnyMealType = Enum.GetValues<MealType>().First();

    // ---- Validation rules (no database needed) ----

    [TestMethod]
    [DataRow(-1)]
    [DataRow(5001)]
    [DataRow(6000)]
    public void GivenCaloriesOutOfRange_WhenSubmitted_ThenItIsRejected(int calories)
    {
        var meal = ValidMeal();
        meal.Calories = calories;

        Assert.IsTrue(HasErrorFor(Validate(meal), nameof(MealLogViewModel.Calories)));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(5000)]
    public void GivenCaloriesAtTheLimits_WhenSubmitted_ThenItIsAccepted(int calories)
    {
        var meal = ValidMeal();
        meal.Calories = calories;

        Assert.IsFalse(HasErrorFor(Validate(meal), nameof(MealLogViewModel.Calories)));
    }

    [TestMethod]
    public void GivenNoDescription_WhenSubmitted_ThenItIsRejected()
    {
        var meal = ValidMeal();
        meal.Description = "";

        Assert.IsTrue(HasErrorFor(Validate(meal), nameof(MealLogViewModel.Description)));
    }

    [TestMethod]
    public void GivenDescriptionLongerThan300_WhenSubmitted_ThenItIsRejected()
    {
        var meal = ValidMeal();
        meal.Description = new string('a', 301);

        Assert.IsTrue(HasErrorFor(Validate(meal), nameof(MealLogViewModel.Description)));
    }

    [TestMethod]
    public void GivenFutureDate_WhenSubmitted_ThenItIsRejected()
    {
        var meal = ValidMeal();
        meal.LogDate = DateOnly.FromDateTime(DateTime.Today.AddDays(2));

        Assert.IsTrue(HasErrorFor(Validate(meal), nameof(MealLogViewModel.LogDate)));
    }

    [TestMethod]
    public void GivenValidMeal_WhenSubmitted_ThenItIsAccepted()
    {
        Assert.IsEmpty(Validate(ValidMeal()));
    }

    // ---- Web behaviour (real database) ----

    private static List<KeyValuePair<string, string>> MealForm(string calories, string description = "Oats and banana") =>
    [
        new("LogDate", DateTime.Today.ToString("yyyy-MM-dd")), new("MealType", AnyMealType.ToString()),
        new("Description", description), new("Calories", calories)
    ];

    // Makes an HTTP client that acts as a specific user.
    private static HttpClient As(HealthTrackFactory f, string userId)
    {
        var http = f.CreateTestClient(AppRoles.Client);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    // The Gherkin scenario: 6000 calories shows an error and nothing is saved.
    [TestMethod]
    public async Task GivenCaloriesOf6000_WhenClientSubmitsTheForm_ThenErrorIsShownAndNoLogIsSaved()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("ml-c1@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/MealLogs/Create", "/MealLogs/Create", MealForm("6000"));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "Calories"));
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(0, await db.MealLogs.CountAsync(l => l.ClientId == clientId));
    }

    // A valid meal log is saved for the client with the values from the form.
    [TestMethod]
    public async Task GivenValidMealLog_WhenClientSubmits_ThenItIsSavedForTheClient()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("ml-c2@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/MealLogs/Create", "/MealLogs/Create", MealForm("400"));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = await db.MealLogs.AsNoTracking().SingleAsync(l => l.ClientId == clientId);
        Assert.AreEqual("Oats and banana", saved.Description);
        Assert.AreEqual(400, saved.Calories);
        Assert.AreEqual(AnyMealType, saved.MealType);
    }

    // Another client can neither open the edit page nor delete someone else's meal log.
    [TestMethod]
    public async Task GivenAnotherClientsMealLog_WhenEditedOrDeleted_ThenAccessIsDeniedAndLogStays()
    {
        using var f = new HealthTrackFactory();
        var owner = await f.CreateUserAsync("ml-owner@test.local", "Str0ng!Pass", AppRoles.Client);
        var other = await f.CreateUserAsync("ml-other@test.local", "Str0ng!Pass", AppRoles.Client);
        int logId;
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var log = new MealLog
            {
                ClientId = owner, LogDate = DateOnly.FromDateTime(DateTime.Today),
                MealType = AnyMealType, Description = "Lunch", Calories = 500
            };
            db.MealLogs.Add(log);
            await db.SaveChangesAsync();
            logId = log.Id;
        }
        using var http = As(f, other);

        var edit = await http.GetAsync($"/MealLogs/Edit/{logId}");
        var delete = await FormHelper.PostFormAsync(http, "/MealLogs/Create", $"/MealLogs/Delete/{logId}", []);

        Assert.AreEqual("/Error/AccessDenied", edit.Headers.Location!.AbsolutePath);
        Assert.AreEqual("/Error/AccessDenied", delete.Headers.Location!.AbsolutePath);
        using var check = f.Services.CreateScope();
        var checkDb = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.IsTrue(await checkDb.MealLogs.AnyAsync(l => l.Id == logId));
    }
}