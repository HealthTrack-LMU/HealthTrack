using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.Services;
using HealthTrack.Filters;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Every unsafe-method request needs an anti-forgery token (REQ-NF-SEC-3.6); per-action attributes stay as documentation.
// Pages are never cached by the browser, so Back after logout cannot show health data; static files are not MVC and stay cacheable.
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    options.Filters.Add(new ResponseCacheAttribute { NoStore = true, Location = ResponseCacheLocation.None });
    // Due reminders are created once per request for signed-in users (REQ-FUNC-8.1).
    options.Filters.Add<ReminderActionFilter>();
});

// The anti-forgery cookie follows the same rules as the auth cookie (REQ-NF-SEC-3.2, 3.6).
builder.Services.AddAntiforgery(o =>
{
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.SameSite = SameSiteMode.Lax;
});

// AES-256-GCM encryption at rest (REQ-NF-SEC-3.3). A missing or invalid Encryption:Key stops the app at start-up with a readable message.
builder.Services.AddOptions<EncryptionOptions>()
    .Bind(builder.Configuration.GetSection(EncryptionOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<EncryptionOptions>, EncryptionOptionsValidator>();
builder.Services.AddSingleton<IEncryptionService, EncryptionService>();

// One ApplicationDbContext per request, disposed at the end of it (REQ-NF-RELY-5.3).
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' was not found. Set it with: dotnet user-secrets set \"ConnectionStrings:DefaultConnection\" \"<connection-string>\" --project HealthTrack.csproj (see appsettings.Sample.json), or run scripts/setup-dev-secrets.ps1.");
builder.Services.AddDbContext<ApplicationDbContext>(
    options => options.UseSqlServer(connectionString),
    ServiceLifetime.Scoped);

// ASP.NET Core Identity without the default UI; Component 1 supplies the account pages.
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.User.RequireUniqueEmail = true;

        // REQ-FUNC-1.1 password rules.
        options.Password.RequiredLength = 8;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;

        // REQ-FUNC-1.5: lock for 15 minutes after 5 failed attempts.
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.MaxFailedAccessAttempts = 5;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddClaimsPrincipalFactory<ApplicationUserClaimsPrincipalFactory>()
    .AddDefaultTokenProviders();

// Role or ownership violations land on the Access Denied page (SRS 4.1). LoginPath keeps Identity's default /Account/Login.
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Error/AccessDenied";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Lax;

    // BR-09: reject a deactivated or missing user on the next request, then run Identity's own security-stamp check.
    var securityStampCheck = options.Events.OnValidatePrincipal;
    options.Events.OnValidatePrincipal = async context =>
    {
        await ActiveUserValidator.ValidateAsync(context);
        if (context.Principal is not null)
        {
            await securityStampCheck(context);
        }
    };
});

// Fail closed (REQ-FUNC-1.6): an endpoint with no authorization attribute needs a signed-in user.
// Public pages must say [AllowAnonymous] explicitly.
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IAccessScopeService, AccessScopeService>();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IAuditService, AuditService>();

// Optional reminder email (REQ-FUNC-8.6): sends nothing while Smtp:Host is empty.
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<AppointmentService>();
builder.Services.AddScoped<PlanService>();
builder.Services.AddScoped<LogService>();
builder.Services.AddScoped<ProgressService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<AdminUserService>();
builder.Services.AddScoped<FeedbackService>();
builder.Services.AddScoped<DashboardService>();

// Dashboard sample data, read once on first use (UI-only phase).
builder.Services.AddSingleton(sp => DashboardSample.Load(sp.GetRequiredService<IWebHostEnvironment>().ContentRootPath));

var app = builder.Build();

// Validate the encryption key now so a bad key stops the app before migrations run (ValidateOnStart also covers host start).
_ = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<EncryptionOptions>>().Value;

// Apply migrations and seed on every start. This app runs locally for the Viva, so this is intended in all environments.
using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await context.Database.MigrateAsync();
        logger.LogInformation("Database migrations applied.");

        var rolesBefore = await context.Roles.CountAsync();
        var usersBefore = await context.Users.CountAsync();

        await DbSeeder.SeedAsync(
            context,
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>(),
            scope.ServiceProvider.GetRequiredService<IEncryptionService>());

        // Optional extra administrator from user-secrets (SeedAdmin:Email / SeedAdmin:Password).
        await IdentitySeeder.SeedAsync(
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>(),
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            builder.Configuration,
            scope.ServiceProvider.GetRequiredService<ILogger<IdentitySeeder>>());

        var rolesAfter = await context.Roles.CountAsync();
        var usersAfter = await context.Users.CountAsync();
        logger.LogInformation(
            "Seeding finished: {RolesCreated} role(s) and {UsersCreated} user(s) created, {RolesTotal} role(s) and {UsersTotal} user(s) present.",
            rolesAfter - rolesBefore, usersAfter - usersBefore, rolesAfter, usersAfter);
    }
    catch (Exception ex)
    {
        logger.LogError(ex,
            "Database migration or seeding failed. Check the 'DefaultConnection' connection string (appsettings.json or dotnet user-secrets) and that SQL Server LocalDB is running.");
        throw;
    }
}

// Configure the HTTP request pipeline.
// Friendly error pages in every environment, Development included: users never see stack traces (REQ-NF-SEC-3.8).
// Developers read the console log instead; the exception middleware already logs unhandled exceptions.
app.UseExceptionHandler("/Error");
app.UseStatusCodePagesWithReExecute("/Error/Status/{0}");

if (!app.Environment.IsDevelopment())
{
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

// Static files stay public even though the fallback policy now guards every other endpoint.
app.MapStaticAssets().AllowAnonymous();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

// Unknown URLs: with the fallback policy on, a request that matches no endpoint would be sent to login. This anonymous
// catch-all (lowest priority) returns a plain 404 instead, which the status-code middleware turns into the 404 page.
app.MapFallback(() => Results.NotFound()).AllowAnonymous();

app.Run();

// Makes the entry point visible to WebApplicationFactory<Program> in the test project.
public partial class Program { }