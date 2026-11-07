using HealthTrack.ViewModels;

namespace HealthTrack.Tests.Services;

/// <summary>Pure rules of the report period: defaults, explicit values and the two error cases.</summary>
[TestClass]
public sealed class ReportPeriodTests
{
    private static readonly DateOnly Today = new(2026, 11, 4);

    [TestMethod]
    public void Resolve_NoDates_Is30DaysEndingToday()
    {
        var (period, error) = ReportPeriod.Resolve(null, null, Today);

        Assert.IsNull(error);
        Assert.AreEqual(Today, period!.To);
        Assert.AreEqual(Today.AddDays(-29), period.From);
    }

    [TestMethod]
    public void Resolve_ExplicitDates_AreKept()
    {
        var (period, error) = ReportPeriod.Resolve(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), Today);

        Assert.IsNull(error);
        Assert.AreEqual(new ReportPeriod(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)), period);
    }

    [TestMethod]
    public void Resolve_FromAfterTo_IsAnError()
    {
        var (period, error) = ReportPeriod.Resolve(new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 1), Today);

        Assert.IsNull(period);
        Assert.IsFalse(string.IsNullOrWhiteSpace(error));
    }

    [TestMethod]
    public void Resolve_367Days_IsAnError_And366DaysIsAccepted()
    {
        var end = new DateOnly(2026, 11, 4);

        Assert.IsNotNull(ReportPeriod.Resolve(end.AddDays(-365), end, Today).Period);
        var (period, error) = ReportPeriod.Resolve(end.AddDays(-366), end, Today);

        Assert.IsNull(period);
        Assert.IsFalse(string.IsNullOrWhiteSpace(error));
    }
}
