using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Tests.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HealthTrack.Tests.Services;

// BR-04 under load: two overlapping Pending requests approved at the same moment must not both become Approved.
[TestClass]
[TestCategory("Database")]
public sealed class AppointmentConcurrencyTests
{
    private static DateTime Slot(int hour, int minute = 0) =>
        DateTime.SpecifyKind(DateTime.Today.AddDays(1).AddHours(hour).AddMinutes(minute), DateTimeKind.Local)
            .ToUniversalTime();

    [TestMethod]
    public async Task GivenTwoOverlappingPendingRequests_WhenApprovedAtTheSameTime_ThenOnlyOneIsApproved()
    {
        for (var round = 0; round < 5; round++)
        {
            using var factory = new HealthTrackFactory();
            var providerId = await factory.CreateUserAsync("cc-provider@test.local", "Str0ng!Pass", AppRoles.Trainer);
            var clientId = await factory.CreateUserAsync("cc-client@test.local", "Str0ng!Pass", AppRoles.Client);

            int first, second;
            using (var seed = factory.Services.CreateScope())
            {
                var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var a = new Appointment { ClientId = clientId, ProviderId = providerId, StartUtc = Slot(10), EndUtc = Slot(11), ReasonEnc = "x" };
                var b = new Appointment { ClientId = clientId, ProviderId = providerId, StartUtc = Slot(10, 30), EndUtc = Slot(11, 30), ReasonEnc = "x" };
                db.Appointments.AddRange(a, b);
                await db.SaveChangesAsync();
                first = a.Id;
                second = b.Id;
            }

            // Two separate scopes: two DbContexts and two service instances, as two web requests would have.
            using var scopeA = factory.Services.CreateScope();
            using var scopeB = factory.Services.CreateScope();
            var serviceA = scopeA.ServiceProvider.GetRequiredService<AppointmentService>();
            var serviceB = scopeB.ServiceProvider.GetRequiredService<AppointmentService>();

            var results = await Task.WhenAll(
                Task.Run(() => serviceA.ApproveAsync(first, providerId)),
                Task.Run(() => serviceB.ApproveAsync(second, providerId)));

            using var check = factory.Services.CreateScope();
            var checkDb = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var statuses = await checkDb.Appointments.AsNoTracking().Where(x => x.ProviderId == providerId).OrderBy(x => x.Id).Select(x => x.Status).ToListAsync();

            Assert.IsLessThanOrEqualTo(1, statuses.Count(s => s == AppointmentStatus.Approved), $"round {round}: both approved");
            var losers = results.Where(r => !r.Succeeded).ToList();
            Assert.HasCount(statuses.Count(s => s == AppointmentStatus.Pending), losers, $"round {round}");
            foreach (var loser in losers)
            {
                Assert.IsTrue(loser.Outcome is TransitionOutcome.Conflict or TransitionOutcome.InvalidChange);
                Assert.IsFalse(string.IsNullOrWhiteSpace(loser.Message));
            }
        }
    }
}
