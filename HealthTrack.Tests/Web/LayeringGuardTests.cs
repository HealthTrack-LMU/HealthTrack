using HealthTrack.Services;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Tests.Web;

/// <summary>Architecture guard (REQ-NF-SEC-3.3): only services touch IEncryptionService, never controllers.</summary>
[TestClass]
public class LayeringGuardTests
{
    [TestMethod]
    public void NoController_TakesIEncryptionService()
    {
        var offenders = typeof(Program).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .Where(t => t.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IEncryptionService))))
            .Select(t => t.Name)
            .ToList();

        Assert.IsEmpty(offenders, $"Controllers must not use IEncryptionService: {string.Join(", ", offenders)}");
    }
}
