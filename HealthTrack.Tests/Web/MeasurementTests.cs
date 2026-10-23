using System.ComponentModel.DataAnnotations;
using System.Net;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Web;

// REQ-FUNC-5.6 and BR-07, Gherkin:
//   Given I am logged in as a Client on the Add Measurement page
//   When I enter a weight of 900 kg and submit
//   Then the form shows a validation error next to the weight field
//   And no record is saved
// Also: height range, date not in the future, optional blood pressure and heart rate stored encrypted,
// and clients only touch their own measurements.
[TestClass]
[TestCategory("Database")]
public sealed class MeasurementTests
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

    // A valid measurement to start from. Each test then breaks one field.
    private static MeasurementViewModel ValidMeasurement() =>
        new() { WeightKg = 76, HeightCm = 175 };

    // ---- Validation rules (no database needed) ----

    [TestMethod]
    [DataRow(19)]
    [DataRow(501)]
    [DataRow(900)]
    public void GivenWeightOutOfRange_WhenSubmitted_ThenItIsRejected(int kg)
    {
        var m = ValidMeasurement();
        m.WeightKg = kg;

        Assert.IsTrue(HasErrorFor(Validate(m), nameof(MeasurementViewModel.WeightKg)));
    }

    [TestMethod]
    [DataRow(20)]
    [DataRow(500)]
    public void GivenWeightAtTheLimits_WhenSubmitted_ThenItIsAccepted(int kg)
    {
        var m = ValidMeasurement();
        m.WeightKg = kg;

        Assert.IsFalse(HasErrorFor(Validate(m), nameof(MeasurementViewModel.WeightKg)));
    }

    [TestMethod]
    [DataRow(49)]
    [DataRow(251)]
    public void GivenHeightOutOfRange_WhenSubmitted_ThenItIsRejected(int cm)
    {
        var m = ValidMeasurement();
        m.HeightCm = cm;

        Assert.IsTrue(HasErrorFor(Validate(m), nameof(MeasurementViewModel.HeightCm)));
    }

    [TestMethod]
    public void GivenFutureDate_WhenSubmitted_ThenItIsRejected()
    {
        var m = ValidMeasurement();
        m.MeasuredOn = DateOnly.FromDateTime(DateTime.Today.AddDays(2));

        Assert.IsTrue(HasErrorFor(Validate(m), nameof(MeasurementViewModel.MeasuredOn)));
    }

    [TestMethod]
    public void GivenOnlyWeightAndHeight_WhenSubmitted_ThenItIsAccepted()
    {
        // Blood pressure and heart rate are optional.
        Assert.IsEmpty(Validate(ValidMeasurement()));
    }

    [TestMethod]
    public void GivenOnlyOneBloodPressureValue_WhenSubmitted_ThenItIsRejected()
    {
        var m = ValidMeasurement();
        m.Systolic = 120;

        Assert.IsNotEmpty(Validate(m));
    }

    [TestMethod]
    public void GivenSystolicLowerThanDiastolic_WhenSubmitted_ThenItIsRejected()
    {
        var m = ValidMeasurement();
        m.Systolic = 80;
        m.Diastolic = 90;

        Assert.IsTrue(HasErrorFor(Validate(m), nameof(MeasurementViewModel.Systolic)));
    }

    [TestMethod]
    [DataRow(29)]
    [DataRow(221)]
    public void GivenHeartRateOutOfRange_WhenSubmitted_ThenItIsRejected(int bpm)
    {
        var m = ValidMeasurement();
        m.RestingHeartRate = bpm;

        Assert.IsTrue(HasErrorFor(Validate(m), nameof(MeasurementViewModel.RestingHeartRate)));
    }

    // ---- Web behaviour (real database) ----

    private static List<KeyValuePair<string, string>> MeasurementForm(
        string weight, string systolic = "", string diastolic = "", string heartRate = "") =>
    [
        new("MeasuredOn", DateTime.Today.ToString("yyyy-MM-dd")), new("WeightKg", weight), new("HeightCm", "175"),
        new("Systolic", systolic), new("Diastolic", diastolic), new("RestingHeartRate", heartRate)
    ];

    // Makes an HTTP client that acts as a specific user.
    private static HttpClient As(HealthTrackFactory f, string userId)
    {
        var http = f.CreateTestClient(AppRoles.Client);
        http.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId);
        return http;
    }

    // The Gherkin scenario: weight 900 shows an error next to the weight field and nothing is saved.
    [TestMethod]
    public async Task GivenWeightOf900_WhenClientSubmitsTheForm_ThenErrorIsShownAndNothingIsSaved()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("ms-c1@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/Measurements/Create", "/Measurements/Create", MeasurementForm("900"));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(FormHelper.HasFieldError(await response.Content.ReadAsStringAsync(), "WeightKg"));
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.AreEqual(0, await db.HealthMeasurements.CountAsync(m => m.ClientId == clientId));
    }

    // Blood pressure and heart rate are saved encrypted, not as plain text.
    [TestMethod]
    public async Task GivenBloodPressureAndHeartRate_WhenClientSubmits_ThenTheyAreStoredEncrypted()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("ms-c2@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/Measurements/Create", "/Measurements/Create", MeasurementForm("76", "118", "76", "62"));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = await db.HealthMeasurements.AsNoTracking().SingleAsync(m => m.ClientId == clientId);
        Assert.AreEqual(76m, saved.WeightKg);
        Assert.IsFalse(string.IsNullOrEmpty(saved.BloodPressureEnc));
        Assert.IsFalse(string.IsNullOrEmpty(saved.HeartRateEnc));
        Assert.IsFalse(saved.BloodPressureEnc!.Contains("118/76"));
        Assert.AreNotEqual("62", saved.HeartRateEnc);
    }

    // Blood pressure and heart rate left blank are stored as null.
    [TestMethod]
    public async Task GivenNoBloodPressureOrHeartRate_WhenClientSubmits_ThenTheyAreStoredAsNull()
    {
        using var f = new HealthTrackFactory();
        var clientId = await f.CreateUserAsync("ms-c3@test.local", "Str0ng!Pass", AppRoles.Client);
        using var http = As(f, clientId);

        var response = await FormHelper.PostFormAsync(http, "/Measurements/Create", "/Measurements/Create", MeasurementForm("76"));

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var saved = await db.HealthMeasurements.AsNoTracking().SingleAsync(m => m.ClientId == clientId);
        Assert.IsNull(saved.BloodPressureEnc);
        Assert.IsNull(saved.HeartRateEnc);
    }

    // Another client can neither open the edit page nor delete someone else's measurement.
    [TestMethod]
    public async Task GivenAnotherClientsMeasurement_WhenEditedOrDeleted_ThenAccessIsDeniedAndItStays()
    {
        using var f = new HealthTrackFactory();
        var owner = await f.CreateUserAsync("ms-owner@test.local", "Str0ng!Pass", AppRoles.Client);
        var other = await f.CreateUserAsync("ms-other@test.local", "Str0ng!Pass", AppRoles.Client);
        int id;
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var m = new HealthMeasurement
            {
                ClientId = owner, MeasuredOn = DateOnly.FromDateTime(DateTime.Today), WeightKg = 70m, HeightCm = 170m
            };
            db.HealthMeasurements.Add(m);
            await db.SaveChangesAsync();
            id = m.Id;
        }
        using var http = As(f, other);

        var edit = await http.GetAsync($"/Measurements/Edit/{id}");
        var delete = await FormHelper.PostFormAsync(http, "/Measurements/Create", $"/Measurements/Delete/{id}", []);

        Assert.AreEqual("/Error/AccessDenied", edit.Headers.Location!.AbsolutePath);
        Assert.AreEqual("/Error/AccessDenied", delete.Headers.Location!.AbsolutePath);
        using var check = f.Services.CreateScope();
        var checkDb = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.IsTrue(await checkDb.HealthMeasurements.AnyAsync(m => m.Id == id));
    }
}