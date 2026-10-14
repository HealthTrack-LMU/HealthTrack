using HealthTrack.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers;

/// <summary>
/// Friendly 500, 403 and 404 pages (REQ-NF-RELY-5.1, REQ-NF-SEC-3.8). Anonymous so the pages work for visitors too;
/// no-store so a browser never replays an error page. Exception details are never shown here: the framework's
/// exception middleware has already logged them.
/// </summary>
[AllowAnonymous]
[ResponseCache(NoStore = true)]
public class ErrorController : Controller
{
    /// <summary>Target of UseExceptionHandler: an unhandled exception became HTTP 500.</summary>
    public IActionResult Index() => ServerErrorPage(StatusCodes.Status500InternalServerError);

    /// <summary>Target of UseStatusCodePagesWithReExecute for empty error responses such as a bare 403 or 404.</summary>
    public IActionResult Status(int id) => id switch
    {
        StatusCodes.Status403Forbidden => AccessDenied(),
        StatusCodes.Status404NotFound => NotFound(),
        _ => ServerErrorPage(id is >= 400 and <= 599 ? id : StatusCodes.Status500InternalServerError)
    };

    /// <summary>Role or ownership violation (also the Identity cookie's AccessDeniedPath).</summary>
    public IActionResult AccessDenied()
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        SetHomeLink();
        return View("AccessDenied");
    }

    /// <summary>Unknown URL. Hides ControllerBase.NotFound(), which returns a bare result instead of a page.</summary>
    public new IActionResult NotFound()
    {
        Response.StatusCode = StatusCodes.Status404NotFound;
        SetHomeLink();
        return View("NotFound");
    }

    private IActionResult ServerErrorPage(int statusCode)
    {
        Response.StatusCode = statusCode;
        SetHomeLink();

        // The trace id lets a user quote the failure and a developer find it in the log.
        return View("ServerError", new ErrorViewModel { RequestId = HttpContext.TraceIdentifier });
    }

    /// <summary>
    /// Button target: the signed-in user's dashboard, otherwise the home page. These URLs are the SRS 4.1 routes and
    /// mirror the Dashboard entries of the sidebar in _Layout.cshtml; keep the two in step.
    /// </summary>
    private void SetHomeLink()
    {
        var (url, label) = User switch
        {
            { Identity.IsAuthenticated: true } when User.IsInRole(AppRoles.Administrator) => ("/Dashboard/Admin", "Go to my dashboard"),
            { Identity.IsAuthenticated: true } when User.IsInRole(AppRoles.Trainer) => ("/Dashboard/Trainer", "Go to my dashboard"),
            { Identity.IsAuthenticated: true } when User.IsInRole(AppRoles.Client) => ("/Dashboard/Client", "Go to my dashboard"),
            _ => ("/", "Go to the home page")
        };

        ViewData["HomeUrl"] = url;
        ViewData["HomeLabel"] = label;
    }
}
