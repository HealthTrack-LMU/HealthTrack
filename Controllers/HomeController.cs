using HealthTrack.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HealthTrack.Controllers
{
    // Public home and privacy pages; signed-in users are redirected to their dashboard.
    [AllowAnonymous]
    public class HomeController : Controller
    {
        // Signed-in users go straight to their dashboard (REQ-FUNC-1.7); visitors see the home page.
        public IActionResult Index()
        {
            if (User.Identity?.IsAuthenticated == true)
            {
                return Redirect(DashboardRoutes.For(User));
            }

            return View();
        }

        public IActionResult Privacy()
        {
            return View();
        }
    }
}
