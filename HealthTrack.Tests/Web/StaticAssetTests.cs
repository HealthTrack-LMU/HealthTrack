using System.Text.RegularExpressions;

namespace HealthTrack.Tests.Web;

/// <summary>Offline guard: the app must run without a network, so every local script and stylesheet the Component 7 pages use must exist on disk.</summary>
[TestClass]
public sealed partial class StaticAssetTests
{
    private static string Root => SourceScanTests.Root;

    [GeneratedRegex("~/((?:lib|js|css)/[^\"'\\s)?]+)")]
    private static partial Regex LocalAsset();

    [TestMethod]
    public void ChartJs_IsRestoredAndNotEmpty()
    {
        var path = Path.Combine(Root, "wwwroot", "lib", "chartjs", "dist", "chart.umd.js");

        Assert.IsTrue(File.Exists(path), "chart.umd.js is missing: run libman restore.");
        Assert.IsGreaterThan(100 * 1024, new FileInfo(path).Length, "chart.umd.js looks empty or truncated.");
    }

    [TestMethod]
    public void ClientDashboardScript_Exists_AndIsReferencedByTheView_AndNeverUsesInnerHtml()
    {
        var script = Path.Combine(Root, "wwwroot", "js", "client-dashboard.js");
        var view = File.ReadAllText(Path.Combine(Root, "Views", "Dashboard", "Client.cshtml"));

        Assert.IsTrue(File.Exists(script), "wwwroot/js/client-dashboard.js is missing.");
        Assert.Contains("~/js/client-dashboard.js", view);
        Assert.Contains("~/lib/chartjs/dist/chart.umd.js", view);
        var text = File.ReadAllText(script);
        Assert.DoesNotContain("innerHTML", text, "Use textContent only: chart data and messages must never be parsed as HTML.");
        Assert.DoesNotContain("outerHTML", text);
        Assert.DoesNotContain("insertAdjacentHTML", text);
    }

    [TestMethod]
    public void EveryLocalAssetReferencedByProgressReportsAndLayoutViews_ExistsOnDisk()
    {
        var views = new List<string>
        {
            Path.Combine(Root, "Views", "Progress", "Index.cshtml"),
            Path.Combine(Root, "Views", "Dashboard", "Client.cshtml"),
            Path.Combine(Root, "Views", "Trainer", "Client.cshtml"),
            Path.Combine(Root, "Views", "Shared", "_Layout.cshtml")
        };
        views.AddRange(Directory.GetFiles(Path.Combine(Root, "Views", "Reports"), "*.cshtml"));

        var missing = new List<string>();
        var checkedCount = 0;
        foreach (var view in views)
        {
            foreach (Match match in LocalAsset().Matches(File.ReadAllText(view)))
            {
                checkedCount++;
                if (!File.Exists(Path.Combine(Root, "wwwroot", match.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar))))
                {
                    missing.Add($"{Path.GetRelativePath(Root, view)} -> {match.Groups[1].Value}");
                }
            }
        }

        Assert.IsGreaterThan(5, checkedCount, "The scan found almost no references; the pattern may be wrong.");
        Assert.IsEmpty(missing, "Missing local assets: " + string.Join("; ", missing));
    }
}
