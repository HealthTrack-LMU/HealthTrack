using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthTrack.Tests.Web;

/// <summary>One captured log entry.</summary>
public sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception);

/// <summary>Logger provider that keeps every entry in memory so tests can assert on logging.</summary>
public sealed class TestLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyCollection<LogEntry> Entries => _entries.ToArray();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _entries);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(string category, ConcurrentQueue<LogEntry> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Enqueue(new LogEntry(category, logLevel, formatter(state, exception), exception));
    }
}

/// <summary>Test-only controller added through AddApplicationPart; it never ships with the app.</summary>
[Route("__test")]
public sealed class TestController : Controller
{
    [HttpGet("throw")]
    [AllowAnonymous]
    public IActionResult Throw() => throw new InvalidOperationException("secret detail 12345");

    // Renders the real home view inside the real layout at a path under a nav link, to test active-link highlighting.
    [HttpGet("/Progress/__test")]
    [AllowAnonymous]
    public IActionResult UnderClientProgress() => View("~/Views/Home/Index.cshtml");

    [HttpGet("/Dashboard/Trainer/__test")]
    [AllowAnonymous]
    public IActionResult UnderTrainerDashboard() => View("~/Views/Home/Index.cshtml");

    // Authentication foundation: one endpoint for any signed-in user, one for Administrators only.
    [HttpGet("protected")]
    [Authorize]
    public IActionResult Protected() => Content("ok");

    [HttpGet("admin-only")]
    [Authorize(Roles = AppRoles.Administrator)]
    public IActionResult AdminOnly() => Content("ok");

    [HttpGet("forbid")]
    [AllowAnonymous]
    public IActionResult ForbidWithoutBody() => StatusCode(403);
}

/// <summary>Deliberately carries no authorization attribute: only the fallback policy can protect it (test-only).</summary>
[Route("__test")]
public sealed class FallbackProbeController : Controller
{
    [HttpGet("unmarked")]
    public IActionResult Unmarked() => Content("ok");

    // POST with no anti-forgery attribute: only the global filter can protect it.
    [HttpPost("post-no-token-attribute")]
    [AllowAnonymous]
    public IActionResult PostWithoutAttribute() => Content("posted");
}

/// <summary>Test-only endpoints that use the access-scope service the way a real controller must.</summary>
[Route("__test/scope")]
[Authorize]
public sealed class ScopeProbeController(IAccessScopeService scope, ApplicationDbContext context) : Controller
{
    // Ignores any clientId in the request: the owner comes from the signed-in principal only.
    [HttpGet("my-logs")]
    public async Task<IActionResult> MyLogs(string? clientId) =>
        Content((await scope.ScopeToCurrentUser(context.WorkoutLogs, l => l.ClientId).CountAsync()).ToString());

    // A clientId from the request is only a candidate: it is checked, never trusted.
    [HttpPost("client-logs")]
    public async Task<IActionResult> ClientLogs([FromForm] string clientId)
    {
        if (!await scope.CanAccessClientAsync(clientId))
        {
            return Forbid();
        }

        return Content((await context.WorkoutLogs.CountAsync(l => l.ClientId == clientId)).ToString());
    }

    // Missing and forbidden ids must look identical.
    [HttpGet("log/{id:int}")]
    public async Task<IActionResult> Log(int id)
    {
        var log = await scope.ScopeToCurrentUser(context.WorkoutLogs, l => l.ClientId).FirstOrDefaultAsync(l => l.Id == id);
        return log is null ? Forbid() : Content(log.ExerciseName);
    }
}

/// <summary>
/// Test-only stand-in for a future client-data page (e.g. a client's workout logs): Client and Trainer roles only,
/// then the ownership check. Registered only in the test host.
/// </summary>
[Route("__test/clients")]
[Authorize(Roles = $"{AppRoles.Client},{AppRoles.Trainer}")]
public sealed class ClientDataProbeController(IAccessScopeService scope) : Controller
{
    [HttpGet("{clientId}/workout-logs")]
    public async Task<IActionResult> WorkoutLogs(string clientId) =>
        await scope.CanAccessClientAsync(clientId) ? Content("logs") : Forbid();
}

/// <summary>Signs a request in as Client, Trainer or Administrator from the X-Test-Role header.</summary>
public sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string RoleHeader = "X-Test-Role";
    public const string UserIdHeader = "X-Test-UserId";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(RoleHeader, out var role) || string.IsNullOrWhiteSpace(role))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, Request.Headers.TryGetValue(UserIdHeader, out var uid) ? uid.ToString() : $"test-{role}"),
            new Claim(ClaimTypes.Name, $"{role.ToString().ToLowerInvariant()}@test.local"),
            new Claim("FullName", $"Test {role}"),
            new Claim(ClaimTypes.Role, role.ToString())
        };
        var identity = new ClaimsIdentity(claims, SchemeName);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

/// <summary>
/// Hosts the real application against a throwaway LocalDB database (HealthTrack_Tests_&lt;guid&gt;). Startup migrates and
/// seeds it; it is deleted on dispose. Throws AssertInconclusiveException when LocalDB cannot be reached.
/// </summary>
public sealed class HealthTrackFactory : WebApplicationFactory<Program>
{
    private const string LocalDb = "Server=(localdb)\\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=15";

    private readonly string _environment;
    private readonly string _connectionString;
    private readonly bool _useTestAuthentication;

    /// <param name="environment">Hosting environment name.</param>
    /// <param name="useTestAuthentication">
    /// true (default): the X-Test-Role header scheme is the default authenticate scheme. false: only the real Identity
    /// cookie flow exists, for login, lockout and logout tests.
    /// </param>
    public HealthTrackFactory(string environment = "Development", bool useTestAuthentication = true)
    {
        _useTestAuthentication = useTestAuthentication;
        try
        {
            using var probe = new SqlConnection($"{LocalDb};Database=master");
            probe.Open();
        }
        catch (SqlException ex)
        {
            Assert.Inconclusive($"SQL Server LocalDB (localdb)\\MSSQLLocalDB is not reachable, so the web tests were skipped: {ex.Message}");
        }

        _environment = environment;
        _connectionString = $"{LocalDb};Database=HealthTrack_Tests_{Guid.NewGuid():N};MultipleActiveResultSets=true";
    }

    public TestLoggerProvider Logs { get; } = new();

    /// <summary>Optional fake clock; set before the first request.</summary>
    public TimeProvider? Clock { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);

        // UseSetting reaches the host configuration early enough for the value Program.cs reads before Build().
        builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);

        // Dummy valid AES-256 key (32 zero-ish bytes, Base64) and the HTTPS port the redirect middleware targets.
        builder.UseSetting("Encryption:Key", Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 1)).ToArray()));
        builder.UseSetting("HTTPS_PORT", "5001");

        builder.ConfigureLogging(logging => logging.AddProvider(Logs));

        builder.ConfigureTestServices(services =>
        {
            if (Clock is not null)
            {
                services.AddSingleton(Clock);
            }

            // Every test host seeds the demo accounts, which hashes their passwords. A low iteration count keeps the suite fast;
            // hashes carry their own count, so verification still works. Production keeps the Identity default.
            services.Configure<Microsoft.AspNetCore.Identity.PasswordHasherOptions>(o => o.IterationCount = 1000);

            services.AddControllersWithViews().AddApplicationPart(typeof(TestController).Assembly);

            if (_useTestAuthentication)
            {
                services.AddAuthentication()
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
                services.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = TestAuthHandler.SchemeName);
            }
        });
    }

    /// <summary>Client that does not follow redirects, optionally signed in as one of the AppRoles.</summary>
    public HttpClient CreateTestClient(string? role = null)
    {
        // https base address: the Identity cookie is Secure, so the client's cookie jar only returns it over https.
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        if (role is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role);
        }

        return client;
    }

    /// <summary>Creates a user in one role through UserManager and returns the user id.</summary>
    public async Task<string> CreateUserAsync(
        string email, string password, string role, bool isActive = true, bool lockoutEnabled = true)
    {
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FullName = $"Test {role}",
            DateOfBirth = new DateOnly(1990, 1, 1),
            Gender = "Other",
            HeightCm = 170m,
            PrivacyConsentAt = DateTime.UtcNow,
            IsActive = isActive
        };
        Assert.IsTrue((await users.CreateAsync(user, password)).Succeeded);
        Assert.IsTrue((await users.AddToRoleAsync(user, role)).Succeeded);
        if (!lockoutEnabled)
        {
            await users.SetLockoutEnabledAsync(user, false);
        }

        return user.Id;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                using var scope = Services.CreateScope();
                scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureDeleted();
            }
            catch (Exception)
            {
                // Best-effort cleanup; the database name is unique so a leftover cannot affect other runs.
            }
        }

        base.Dispose(disposing);
    }
}
