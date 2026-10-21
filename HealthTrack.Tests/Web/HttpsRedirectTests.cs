using Microsoft.AspNetCore.Mvc.Testing;

namespace HealthTrack.Tests.Web;

/// <summary>REQ-NF-SEC-3.2: HTTP requests are redirected to HTTPS. (Cookie flags: AuthFoundationTests.)</summary>
[TestClass]
[TestCategory("Database")]
public class HttpsRedirectTests
{
    [TestMethod]
    public async Task HttpRequest_IsRedirectedToHttps()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("http://localhost")
        });

        var response = await client.GetAsync("/");

        Assert.IsTrue(response.StatusCode is System.Net.HttpStatusCode.TemporaryRedirect or System.Net.HttpStatusCode.PermanentRedirect, response.StatusCode.ToString());
        StringAssert.StartsWith(response.Headers.Location!.ToString(), "https://");
    }
}
