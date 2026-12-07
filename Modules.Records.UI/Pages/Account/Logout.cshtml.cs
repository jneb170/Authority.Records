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
public class LogoutModel(SignInManager<ApplicationUser> signInManager) : PageModel
{
    public IActionResult OnGet() =>
        User.Identity?.IsAuthenticated == true ? Page() : LocalRedirect("~/account/login");

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.Identity?.IsAuthenticated == true)
            await signInManager.SignOutAsync();
        return LocalRedirect("~/account/login");
    }
}
