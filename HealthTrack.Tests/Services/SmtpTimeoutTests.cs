using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using HealthTrack.Services;
using HealthTrack.Tests.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HealthTrack.Tests.Services;

// REQ-FUNC-8.6: a mail server that never answers must not hold a request for more than about 5 seconds.
[TestClass]
public sealed class SmtpTimeoutTests
{
    private const string Address = "timeout.user@example.test";
    private const string Password = "S3cretPassw0rd";

    private static SmtpEmailSender SenderFor(int port, TestLoggerProvider logs) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Smtp:Host"] = "127.0.0.1", ["Smtp:Port"] = port.ToString(), ["Smtp:EnableSsl"] = "false",
            ["Smtp:User"] = "mailuser", ["Smtp:Password"] = Password
        }).Build(), LoggerFactory.Create(b => b.AddProvider(logs)).CreateLogger<SmtpEmailSender>());

    private static void AssertLogsAreClean(TestLoggerProvider logs)
    {
        var text = string.Join("\n", logs.Entries.Select(e => e.Message + e.Exception));
        Assert.DoesNotContain(Address, text);
        Assert.DoesNotContain(Password, text);
    }

    // 8. The server accepts the connection and then says nothing.
    [TestMethod, Timeout(20000, CooperativeCancellation = true)]
    public async Task GivenServerAcceptsAndStaysSilent_WhenSending_ThenFalseInUnderEightSeconds()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var accepted = listener.AcceptTcpClientAsync();   // accepted, never written to
            var logs = new TestLoggerProvider();

            var clock = Stopwatch.StartNew();
            var sent = await SenderFor(port, logs).SendAsync(Address, "Subject", "Body");
            clock.Stop();

            Assert.IsFalse(sent);
            Assert.IsLessThan(8000, clock.ElapsedMilliseconds);
            AssertLogsAreClean(logs);
            if (accepted.IsCompletedSuccessfully) accepted.Result.Dispose();
        }
        finally
        {
            listener.Stop();
        }
    }

    // 9. Closed straight away, and a refused port: still false and quick, with clean logs.
    [TestMethod, Timeout(20000, CooperativeCancellation = true)]
    public async Task GivenServerClosesImmediately_WhenSending_ThenFalseQuicklyWithCleanLogs()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = Task.Run(async () => (await listener.AcceptTcpClientAsync()).Dispose());
            var logs = new TestLoggerProvider();

            var clock = Stopwatch.StartNew();
            var sent = await SenderFor(port, logs).SendAsync(Address, "Subject", "Body");

            Assert.IsFalse(sent);
            Assert.IsLessThan(8000, clock.ElapsedMilliseconds);
            AssertLogsAreClean(logs);
        }
        finally
        {
            listener.Stop();
        }
    }

    [TestMethod, Timeout(20000, CooperativeCancellation = true)]
    public async Task GivenRefusedPort_WhenSending_ThenFalseQuicklyWithCleanLogs()
    {
        var logs = new TestLoggerProvider();

        var clock = Stopwatch.StartNew();
        var sent = await SenderFor(1, logs).SendAsync(Address, "Subject", "Body");

        Assert.IsFalse(sent);
        Assert.IsLessThan(8000, clock.ElapsedMilliseconds);
        AssertLogsAreClean(logs);
    }
}
