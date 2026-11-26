using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Modules.Records.UI.Authorization;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Pages.Account;

/// <summary>
/// Shown when a signed-in user requests a page they may not open (the cookie handler's AccessDeniedPath).
/// Previously this redirected to the login page, which looked like being signed out. A page of a module the
/// agency switched off is sent here with <c>?module=</c> (<see cref="PageRefusalResultHandler"/>, roadmap 1.3), and
/// then says the module is switched off rather than blame the user's role; the key is checked against the agency's
/// modules first, so a made-up link cannot claim it.
/// </summary>
[AllowAnonymous]
public class AccessDeniedModel(PageRefusalExplainer explainer) : PageModel
{
    /// <summary>Set when the agency does not use the module named in the link.</summary>
    public ModuleSwitchedOffText? SwitchedOff { get; private set; }

    /// <summary>Where a full page load of a switched-off module's page is sent.</summary>
    public static string ModuleSwitchedOffPath(string moduleKey) => $"/account/access-denied?module={Uri.EscapeDataString(moduleKey)}";

    public async Task OnGetAsync(string? module)
    {
        if (User.Identity?.IsAuthenticated != true || string.IsNullOrWhiteSpace(module))
            return;

        if (await explainer.SwitchedOffModuleAsync(module) is { } info)
            SwitchedOff = new ModuleSwitchedOffText(info, explainer.CauseOf(info));
    }
}
