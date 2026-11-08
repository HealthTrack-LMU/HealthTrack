using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Tests.Web;

/// <summary>Reflection checks that fail closed: a future controller or action without an explicit authorization attribute breaks the build.</summary>
[TestClass]
public sealed class AuthorizationConventionTests
{
    // Controllers that are intentionally public, with the reason. Anything else marked [AllowAnonymous] fails the test.
    private static readonly Dictionary<string, string> PublicControllers = new()
    {
        ["AccountController"] = "register, login and logout are reachable before signing in",
        ["ErrorController"] = "403, 404 and 500 pages must render for visitors too",
        ["HomeController"] = "the public home and privacy pages (signed-in users are redirected to their dashboard)"
    };

    // SRS 4.1/4.3 controllers that hold individual logs or personal data (BR-08): Administrator must never be allowed.
    // Table-driven, so each one is checked as soon as the controller exists. Reports is aggregate and not listed.
    private static readonly string[] PersonalDataControllers =
    [
        "WorkoutPlansController", "DietPlansController", "WorkoutLogsController", "MealLogsController",
        "MeasurementsController", "AppointmentsController", "ProgressController", "FeedbackController",
        "TrainerController"
    ];

    private static IEnumerable<Type> WebControllers() =>
        typeof(Program).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(t));

    private static IEnumerable<MethodInfo> Actions(Type controller) =>
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName && m.GetCustomAttribute<NonActionAttribute>() is null);

    private static bool IsCovered(Type controller, MethodInfo action) =>
        controller.GetCustomAttributes<AuthorizeAttribute>(true).Any()
        || controller.GetCustomAttributes<AllowAnonymousAttribute>(true).Any()
        || action.GetCustomAttributes<AuthorizeAttribute>(true).Any()
        || action.GetCustomAttributes<AllowAnonymousAttribute>(true).Any();

    private static IEnumerable<string> RolesOf(Type controller, MethodInfo action) =>
        controller.GetCustomAttributes<AuthorizeAttribute>(true).Concat(action.GetCustomAttributes<AuthorizeAttribute>(true))
            .Where(a => !string.IsNullOrWhiteSpace(a.Roles))
            .SelectMany(a => a.Roles!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    // Returns a problem description per violation; empty when the controller is safe for administrators.
    private static IEnumerable<string> AdministratorProblems(Type controller)
    {
        foreach (var action in Actions(controller))
        {
            if (controller.GetCustomAttributes<AllowAnonymousAttribute>(true).Any() || action.GetCustomAttributes<AllowAnonymousAttribute>(true).Any())
            {
                yield return $"{controller.Name}.{action.Name} is anonymous";
                continue;
            }

            var roles = RolesOf(controller, action).ToList();
            if (roles.Count == 0)
            {
                yield return $"{controller.Name}.{action.Name} has no role restriction, so Administrators could open it";
            }
            else if (roles.Contains(AppRolesAdministrator))
            {
                yield return $"{controller.Name}.{action.Name} allows Administrator";
            }
        }
    }

    private const string AppRolesAdministrator = "Administrator";

    [TestMethod]
    public void EveryControllerAction_HasAuthorizeOrAllowAnonymous()
    {
        var controllers = WebControllers().ToList();
        Assert.IsGreaterThan(0, controllers.Count);

        var missing = controllers.SelectMany(c => Actions(c).Where(a => !IsCovered(c, a)).Select(a => $"{c.Name}.{a.Name}")).ToList();

        Assert.IsEmpty(missing, "Actions without [Authorize] or [AllowAnonymous]: " + string.Join(", ", missing));
    }

    [TestMethod]
    public void AllowAnonymousControllers_AreOnTheIntentionallyPublicList()
    {
        var anonymous = WebControllers()
            .Where(c => c.GetCustomAttributes<AllowAnonymousAttribute>(true).Any() || Actions(c).Any(a => a.GetCustomAttributes<AllowAnonymousAttribute>(true).Any()))
            .Select(c => c.Name)
            .ToList();

        var unexpected = anonymous.Except(PublicControllers.Keys).ToList();

        Assert.IsEmpty(unexpected, "Public controllers not on the allow-list (add them with a reason, or protect them): " + string.Join(", ", unexpected));
    }

    [TestMethod]
    public void PersonalDataControllers_NeverAllowAdministrator()
    {
        var present = WebControllers().Where(c => PersonalDataControllers.Contains(c.Name)).ToList();

        var problems = present.SelectMany(AdministratorProblems).ToList();

        Assert.IsEmpty(problems, string.Join("; ", problems));
    }

    // P1: every AdminUsersController action is Administrator-only, and every POST validates the anti-forgery token
    // (globally through AutoValidateAntiforgeryToken, or explicitly with the attribute).
    [TestMethod]
    public void AdminUsersController_IsAdministratorOnly_AndEveryPostIsForgeryProtected()
    {
        var controller = typeof(HealthTrack.Controllers.AdminUsersController);
        Assert.IsTrue(controller.GetCustomAttributes<AuthorizeAttribute>(true).Any(a => a.Roles == "Administrator"));
        Assert.IsFalse(controller.GetCustomAttributes<AllowAnonymousAttribute>(true).Any());

        var actions = Actions(controller).ToList();
        Assert.IsGreaterThanOrEqualTo(7, actions.Count);   // Index, Create x2, Deactivate, Reactivate, Assign, Unassign
        foreach (var action in actions)
        {
            Assert.IsFalse(action.GetCustomAttributes<AllowAnonymousAttribute>(true).Any(), action.Name);
            Assert.IsTrue(RolesOf(controller, action).All(r => r == "Administrator"), action.Name);
        }

        var posts = actions.Where(a => a.GetCustomAttributes<HttpPostAttribute>().Any()).ToList();
        Assert.IsGreaterThanOrEqualTo(5, posts.Count);
        foreach (var post in posts)
        {
            Assert.IsTrue(post.GetCustomAttributes<ValidateAntiForgeryTokenAttribute>().Any(), $"{post.Name} lacks [ValidateAntiForgeryToken].");
        }
    }

    // P5: the Trainer's client pages and the feedback POST are Trainer-only, and every POST validates the anti-forgery token.
    [TestMethod]
    [DataRow("TrainerController")]
    [DataRow("FeedbackController")]
    public void TrainerClientControllers_AreTrainerOnly_AndEveryPostIsForgeryProtected(string name)
    {
        var controller = WebControllers().Single(c => c.Name == name);
        var actions = Actions(controller).ToList();
        Assert.IsNotEmpty(actions);

        foreach (var action in actions)
        {
            Assert.IsFalse(action.GetCustomAttributes<AllowAnonymousAttribute>(true).Any(), $"{name}.{action.Name}");
            CollectionAssert.AreEqual(new[] { "Trainer" }, RolesOf(controller, action).Distinct().ToArray(), $"{name}.{action.Name}");
            if (action.GetCustomAttributes<HttpPostAttribute>().Any())
            {
                Assert.IsTrue(action.GetCustomAttributes<ValidateAntiForgeryTokenAttribute>().Any(), $"{name}.{action.Name} lacks [ValidateAntiForgeryToken].");
            }
        }
    }

    [TestMethod]
    public void AdministratorCheck_FlagsControllersThatAllowAdministrator()
    {
        Assert.IsNotEmpty(AdministratorProblems(typeof(LeakyAdminController)).ToList());
        Assert.IsNotEmpty(AdministratorProblems(typeof(UnrestrictedController)).ToList());
        Assert.IsNotEmpty(AdministratorProblems(typeof(AnonymousController)).ToList());
        Assert.IsEmpty(AdministratorProblems(typeof(SafeController)).ToList());
    }

    // Actions that take a client id AND are meant for Administrators (aggregate use). Empty on purpose: BR-08 says none.
    private static readonly string[] AdministratorClientIdAllowList = [];

    private static bool TakesClientId(MethodInfo action) =>
        action.GetParameters().Any(p => string.Equals(p.Name, "clientId", StringComparison.OrdinalIgnoreCase));

    // Problems for actions of this controller that take a clientId and let an Administrator in.
    private static IEnumerable<string> ClientIdProblems(Type controller) =>
        Actions(controller).Where(TakesClientId)
            .Where(a => !AdministratorClientIdAllowList.Contains($"{controller.Name}.{a.Name}"))
            .SelectMany(a => AdministratorProblems(controller).Where(p => p.StartsWith($"{controller.Name}.{a.Name} ", StringComparison.Ordinal)));

    [TestMethod]
    public void ActionsWithClientIdParameter_NeverAllowAdministrator()
    {
        var problems = WebControllers().SelectMany(ClientIdProblems).ToList();

        Assert.IsEmpty(problems, "Administrator-reachable actions with a clientId parameter (BR-08): " + string.Join("; ", problems));
    }

    [TestMethod]
    public void ClientIdCheck_FlagsAnAdministratorReachableAction()
    {
        Assert.IsNotEmpty(ClientIdProblems(typeof(ClientIdLeakController)).ToList());
        Assert.IsEmpty(ClientIdProblems(typeof(SafeClientIdController)).ToList());
    }

    [Authorize(Roles = "Client,Administrator")]
    private sealed class ClientIdLeakController : Controller { public IActionResult Show(string clientId) => View(); }

    [Authorize(Roles = "Client,Trainer")]
    private sealed class SafeClientIdController : Controller { public IActionResult Show(string clientId) => View(); }

    [Authorize(Roles = "Client,Administrator")]
    private sealed class LeakyAdminController : Controller { public IActionResult Index() => View(); }

    [Authorize]
    private sealed class UnrestrictedController : Controller { public IActionResult Index() => View(); }

    [AllowAnonymous]
    private sealed class AnonymousController : Controller { public IActionResult Index() => View(); }

    [Authorize(Roles = "Client,Trainer")]
    private sealed class SafeController : Controller { public IActionResult Index() => View(); }
}
