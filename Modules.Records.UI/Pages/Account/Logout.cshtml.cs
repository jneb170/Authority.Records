using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Pages.Account;

/// <summary>
/// Signing out (roadmap 1.5, D23): the page shows a "Sign out" button, and its antiforgery-checked POST signs out. A GET
/// never does, so a link or an image on another site cannot end a session nobody chose to end. Signing out ends the session
/// on the server, so no copy of its cookie works afterwards (D2).
/// </summary>
/// <remarks>
/// The token is checked here rather than by the page filter, and only for a signed-in user: a session that ended while the
/// page was open (another tab signed out, the limit) makes the POST anonymous, and its token, issued for that session, no
/// longer matches. That POST changes nothing, so it goes to the sign-in page rather than an error.
/// </remarks>
[IgnoreAntiforgeryToken]
public class LogoutModel(SignInManager<ApplicationUser> signInManager, IAntiforgery antiforgery) : PageModel
{
    public IActionResult OnGet() =>
        User.Identity?.IsAuthenticated == true ? Page() : LocalRedirect("~/account/login");

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.Identity?.IsAuthenticated != true)
            return LocalRedirect("~/account/login");

        // A token from another page or session (this browser signed in again in another tab) signs nothing out: the page is
        // shown again, with a token for the session the browser now holds.
        if (!await antiforgery.IsRequestValidAsync(HttpContext))
            return RedirectToPage();

        await signInManager.SignOutAsync();
        return LocalRedirect("~/account/login");
    }
}
