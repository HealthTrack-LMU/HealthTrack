namespace HealthTrack.Tests;

/// <summary>Smoke test confirming the test project builds, runs and can reference the web project.</summary>
[TestClass]
public sealed class SmokeTests
{
    [TestMethod]
    public void WebProjectAssembly_IsReferenced()
    {
        // ErrorViewModel lives in the web project, so this proves the ProjectReference resolves.
        Assert.AreEqual("HealthTrack", typeof(HealthTrack.Models.ErrorViewModel).Assembly.GetName().Name);
    }
}
