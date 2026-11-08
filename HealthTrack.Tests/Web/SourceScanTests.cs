using System.Reflection;
using System.Text.RegularExpressions;
using HealthTrack.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Tests.Web;

/// <summary>
/// Guard tests that read source files and reflect over controllers, so forms and actions added later are covered
/// automatically (REQ-NF-SEC-3.4, 3.6, BR-01). The allowlists are the only things to review when one needs to grow.
/// </summary>
[TestClass]
public sealed partial class SourceScanTests
{
    // Html.Raw uses that are fixed trusted markup, never user data. Key: file relative to the project root.
    private static readonly Dictionary<string, string> HtmlRawAllowList = new()
    {
        ["Views/Shared/_Layout.cshtml"] = "renders the fixed SVG icon paths of the Icons dictionary defined in the same file"
    };

    // Scripts that call the server with GET only (no state change, so no anti-forgery token). Key: file relative to the project root.
    private static readonly Dictionary<string, string> GetOnlyScripts = new()
    {
        ["wwwroot/js/progress.js"] = "reads the three read-only chart endpoints of /Progress with GET",
        ["wwwroot/js/client-dashboard.js"] = "reads the read-only /Progress/WeightData chart feed with GET"
    };

    // Controllers/actions allowed to skip the anti-forgery check. Empty on purpose.
    private static readonly string[] IgnoreAntiforgeryAllowList = [];

    // Properties a user must never be able to set by posting a form (BR-01, BR-02, BR-08). Matched by exact name.
    private static readonly string[] PrivilegedPropertyNames = ["Roles", "IsActive", "TrainerId", "UserId", "ClientId", "Id", "PrivacyConsentAt"];

    // ViewModel.Property pairs that look privileged but are intended. Role: only the Administrator-only
    // AdminUsersController uses CreateStaffViewModel, restricted to Trainer/Administrator by [AllowedValues] (BR-01).
    // ClientId on the two plan ViewModels is the Trainer's client choice on Create: PlanService.CanPlanForAsync
    // checks it against the BR-03 assignment on every create, and Edit overwrites it with the plan's own client.
    private static readonly string[] PrivilegedAllowList =
        ["CreateStaffViewModel.Role", "WorkoutPlanViewModel.ClientId", "DietPlanViewModel.ClientId"];

    internal static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "HealthTrack.csproj")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("HealthTrack.csproj not found above the test output folder.");
    }

    // Production sources only: no bin, obj, test project or migrations.
    private static IEnumerable<string> Files(params string[] extensions) =>
        Directory.EnumerateFiles(Root, "*.*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("bin/") && !f.StartsWith("obj/") && !f.StartsWith("HealthTrack.Tests/")
                        && !f.StartsWith("Migrations/") && !f.StartsWith("wwwroot/lib/"));

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative));

    private static int LineOf(string text, int index) => text.Take(index).Count(c => c == '\n') + 1;

    [GeneratedRegex("<form\\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex FormTag();

    // ---- A: anti-forgery -------------------------------------------------------------------------------------

    [TestMethod]
    public void EveryPostForm_GetsAToken()
    {
        var problems = new List<string>();
        foreach (var file in Files(".cshtml"))
        {
            var text = Read(file);
            foreach (Match m in FormTag().Matches(text))
            {
                if (!Regex.IsMatch(m.Value, "method\\s*=\\s*\"post\"", RegexOptions.IgnoreCase))
                {
                    continue;
                }

                var end = text.IndexOf("</form>", m.Index, StringComparison.OrdinalIgnoreCase);
                var body = end < 0 ? string.Empty : text[m.Index..end];
                var tagHelper = Regex.IsMatch(m.Value, "asp-(action|controller|page|route)");
                if (!tagHelper && !body.Contains("@Html.AntiForgeryToken()"))
                {
                    problems.Add($"{file}:{LineOf(text, m.Index)}");
                }
            }
        }

        Assert.IsEmpty(problems, "POST forms without an anti-forgery token: " + string.Join(", ", problems));
    }

    [TestMethod]
    public void ScriptsThatPost_SendTheToken()
    {
        var problems = Files(".js")
            .Where(f => f.StartsWith("wwwroot/js/"))
            .Where(f => Regex.IsMatch(Read(f), @"fetch\(|\$\.(post|ajax)|XMLHttpRequest"))
            .Where(f => !Read(f).Contains("RequestVerificationToken"))
            .Where(f => !GetOnlyScripts.ContainsKey(f))
            .ToList();

        Assert.IsEmpty(problems, "Scripts that call the server without the anti-forgery token: " + string.Join(", ", problems));
    }

    private static IEnumerable<MethodInfo> UnsafeActions() =>
        typeof(Program).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes().OfType<HttpPostAttribute>().Any()
                        || m.GetCustomAttributes().OfType<HttpPutAttribute>().Any()
                        || m.GetCustomAttributes().OfType<HttpPatchAttribute>().Any()
                        || m.GetCustomAttributes().OfType<HttpDeleteAttribute>().Any());

    [TestMethod]
    public void NoAction_IgnoresAntiforgery()
    {
        var offenders = typeof(Program).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetCustomAttributes<IgnoreAntiforgeryTokenAttribute>().Select(_ => t.Name)
                .Concat(t.GetMethods().Where(m => m.GetCustomAttribute<IgnoreAntiforgeryTokenAttribute>() is not null).Select(m => $"{t.Name}.{m.Name}")))
            .Except(IgnoreAntiforgeryAllowList)
            .ToList();

        Assert.IsEmpty(offenders, "[IgnoreAntiforgeryToken] found on: " + string.Join(", ", offenders));
    }

    [TestMethod]
    public void GlobalAutoValidateFilter_IsRegistered_AndNotDisabledInProgram()
    {
        var program = Read("Program.cs");
        StringAssert.Contains(program, "AutoValidateAntiforgeryTokenAttribute");
        Assert.IsGreaterThan(0, UnsafeActions().Count());
    }

    // ---- B: over-posting -------------------------------------------------------------------------------------

    private static IEnumerable<(MethodInfo Action, ParameterInfo Parameter)> PostParameters() =>
        UnsafeActions().SelectMany(a => a.GetParameters().Select(p => (a, p)));

    [TestMethod]
    public void NoPostAction_BindsAnEntityOrIdentityType()
    {
        var entities = typeof(ApplicationDbContext).GetProperties()
            .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
            .Select(p => p.PropertyType.GetGenericArguments()[0])
            .ToHashSet();

        var offenders = PostParameters()
            .Where(x => entities.Contains(x.Parameter.ParameterType)
                        || typeof(IdentityUser).IsAssignableFrom(x.Parameter.ParameterType)
                        || typeof(IdentityRole).IsAssignableFrom(x.Parameter.ParameterType))
            .Select(x => $"{x.Action.DeclaringType!.Name}.{x.Action.Name}({x.Parameter.Name})")
            .ToList();

        Assert.IsEmpty(offenders, "POST actions bound to entities: " + string.Join(", ", offenders));
    }

    [TestMethod]
    public void PostViewModels_ExposeNoPrivilegedProperty()
    {
        var offenders = PostParameters()
            .Select(x => x.Parameter.ParameterType)
            .Where(t => t.Namespace == "HealthTrack.ViewModels")
            .Distinct()
            // [BindNever] properties cannot be set by a post, so they are not over-posting risks.
            .SelectMany(t => t.GetProperties()
                .Where(p => p.GetCustomAttribute<Microsoft.AspNetCore.Mvc.ModelBinding.BindNeverAttribute>() is null)
                .Select(p => $"{t.Name}.{p.Name}"))
            .Where(full => PrivilegedPropertyNames.Contains(full[(full.IndexOf('.') + 1)..]) || full.EndsWith(".Role"))
            .Except(PrivilegedAllowList)
            .ToList();

        Assert.IsEmpty(offenders, "Privileged properties on bound ViewModels: " + string.Join(", ", offenders));
    }

    // ---- C: output encoding and SQL ---------------------------------------------------------------------------

    [TestMethod]
    public void HtmlRaw_OnlyWhereAllowListed()
    {
        var problems = Files(".cshtml", ".cs")
            .Where(f => !HtmlRawAllowList.ContainsKey(f))
            .SelectMany(f => Regex.Matches(Read(f), @"Html\.Raw|new\s+HtmlString\(|IHtmlHelper\.Raw").Select(m => $"{f}:{LineOf(Read(f), m.Index)}"))
            .ToList();

        Assert.IsEmpty(problems, "Html.Raw / HtmlString outside the allow-list: " + string.Join(", ", problems));
    }

    [TestMethod]
    public void RawSql_IsNeverBuiltFromStrings()
    {
        // Matches FromSqlRaw/ExecuteSqlRaw/SqlQueryRaw whose first argument is interpolated ($") or concatenated (+).
        var call = new Regex("(FromSqlRaw|ExecuteSqlRaw|ExecuteSqlRawAsync|SqlQueryRaw)\\s*(<[^>]*>)?\\s*\\(\\s*(\\$@?\"|@?\"[^\"]*\"\\s*\\+|[A-Za-z_][\\w.]*\\s*\\+)");
        var problems = Files(".cs")
            .SelectMany(f => call.Matches(Read(f)).Select(m => $"{f}:{LineOf(Read(f), m.Index)}"))
            .ToList();

        Assert.IsEmpty(problems, "String-built raw SQL: " + string.Join(", ", problems));
    }
}
