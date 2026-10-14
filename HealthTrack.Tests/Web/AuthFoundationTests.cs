using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthTrack.Tests.Web;

/// <summary>Stage 1 authentication foundation: Identity and cookie options, roles, seeding, access control and auditing.</summary>
[TestClass]
[TestCategory("Database")]
public sealed class AuthFoundationTests
{
    private static IConfiguration Config(string? email, string? password) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SeedAdmin:Email"] = email,
            ["SeedAdmin:Password"] = password
        }).Build();

    [TestMethod]
    public void IdentityOptions_MatchSrsRules()
    {
        using var factory = new HealthTrackFactory();
        var o = factory.Services.GetRequiredService<IOptions<IdentityOptions>>().Value;

        Assert.AreEqual(8, o.Password.RequiredLength);
        Assert.IsTrue(o.Password.RequireUppercase);
        Assert.IsTrue(o.Password.RequireLowercase);
        Assert.IsTrue(o.Password.RequireDigit);
        Assert.IsTrue(o.Password.RequireNonAlphanumeric);
        Assert.IsTrue(o.User.RequireUniqueEmail);
        Assert.IsTrue(o.Lockout.AllowedForNewUsers);
        Assert.AreEqual(5, o.Lockout.MaxFailedAccessAttempts);
        Assert.AreEqual(TimeSpan.FromMinutes(15), o.Lockout.DefaultLockoutTimeSpan);
    }

    [TestMethod]
    public void ApplicationCookie_IsConfiguredSecurely()
    {
        using var factory = new HealthTrackFactory();
        var c = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);

        Assert.AreEqual("/Account/Login", c.LoginPath.Value);
        Assert.IsTrue(c.Cookie.HttpOnly);
        Assert.AreEqual(CookieSecurePolicy.Always, c.Cookie.SecurePolicy);
        Assert.AreEqual(SameSiteMode.Lax, c.Cookie.SameSite);
    }

    [TestMethod]
    public async Task Roles_ExistAfterStartup_AndSeederRunTwiceCreatesNoDuplicates()
    {
        using var factory = new HealthTrackFactory();
        using var scope = factory.Services.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var config = Config("seed.admin@test.local", "Str0ng!Pass");

        await IdentitySeeder.SeedAsync(roles, users, config, scope.ServiceProvider.GetRequiredService<ILogger<IdentitySeeder>>());
        await IdentitySeeder.SeedAsync(roles, users, config, scope.ServiceProvider.GetRequiredService<ILogger<IdentitySeeder>>());

        foreach (var name in new[] { AppRoles.Client, AppRoles.Trainer, AppRoles.Administrator })
        {
            Assert.AreEqual(1, await roles.Roles.CountAsync(r => r.Name == name), name);
        }

        Assert.AreEqual(1, await users.Users.CountAsync(u => u.Email == "seed.admin@test.local"));
        var admin = (await users.FindByEmailAsync("seed.admin@test.local"))!;
        Assert.IsTrue(admin.IsActive);
        CollectionAssert.AreEqual(new[] { AppRoles.Administrator }, (await users.GetRolesAsync(admin)).ToArray());
    }

    [TestMethod]
    [DataRow(null, null)]
    [DataRow("seed.admin@test.local", null)]
    [DataRow("", "Str0ng!Pass")]
    public async Task Seeder_WithoutSecrets_CreatesNoAdminAndWarns(string? email, string? password)
    {
        using var factory = new HealthTrackFactory();
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var before = await users.Users.CountAsync();

        await IdentitySeeder.SeedAsync(
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>(), users, Config(email, password),
            scope.ServiceProvider.GetRequiredService<ILogger<IdentitySeeder>>());

        Assert.AreEqual(before, await users.Users.CountAsync());
        Assert.IsTrue(factory.Logs.Entries.Any(e => e.Level == LogLevel.Warning && e.Message.Contains("SeedAdmin")));
    }

    [TestMethod]
    public async Task Anonymous_ProtectedEndpoint_RedirectsToLogin()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient();

        var response = await client.GetAsync("/__test/protected");

        Assert.AreEqual(System.Net.HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/Account/Login", response.Headers.Location!.AbsolutePath);
    }

    [TestMethod]
    public async Task WrongRole_RedirectsToAccessDenied_Then403Page()
    {
        using var factory = new HealthTrackFactory();
        using var client = factory.CreateTestClient(AppRoles.Client);

        var response = await client.GetAsync("/__test/admin-only");
        Assert.AreEqual(System.Net.HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/Error/AccessDenied", response.Headers.Location!.AbsolutePath);

        var denied = await client.GetAsync(response.Headers.Location);
        Assert.AreEqual(System.Net.HttpStatusCode.Forbidden, denied.StatusCode);
        var html = await denied.Content.ReadAsStringAsync();
        Assert.IsTrue(html.Contains("Access", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("admin-only", html);
    }

    [TestMethod]
    public async Task AuditService_WritesOneRow_WithoutPasswordText()
    {
        using var factory = new HealthTrackFactory();
        using var scope = factory.Services.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditService>();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var before = await context.AuditLogs.CountAsync();

        await audit.LogAsync(null, "Login", "Login succeeded for user");

        Assert.AreEqual(before + 1, await context.AuditLogs.CountAsync());
        var row = await context.AuditLogs.OrderByDescending(a => a.Id).FirstAsync();
        Assert.AreEqual("Login", row.Action);
        Assert.IsFalse((row.Detail ?? "").Contains("password", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(row.CreatedAt > DateTime.UtcNow.AddMinutes(-1));
    }
}
