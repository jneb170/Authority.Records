using System.Security.Claims;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Services;

/// <summary>
/// Who is told, on every page, that this server has a sign-in setting looser than the CJIS Security Policy, or runs the public demo
/// (roadmap 1.5 PR 7a, D18): those who can have it put right. One rule for the React app (<c>GET /api/v1/auth/me</c>) and the pages the
/// host still serves (<c>SignInSettingsBanner.razor</c>), where a Super user works, often the first account on a new server.
/// </summary>
public static class SignInSettingsNotice
{
    /// <summary>Any one of these makes a user one who is told.</summary>
    public static readonly IReadOnlyList<string> ToldPermissions = [Permissions.AdminConfig, Permissions.AdminUsers, Permissions.SuperJurisdictions];

    /// <summary>
    /// Whether there is something to tell <paramref name="user"/>, who holds one of <see cref="ToldPermissions"/>. Never a demo account
    /// while the demo is on, which came to the demo it is about. The demo's own administrator, an account only the seeder makes, is told
    /// of every setting but the demo itself: a server that runs the demo on purpose shows it without a warning, and an agency's own
    /// administrators are still told that it was left on.
    /// </summary>
    public static bool Concerns(ClaimsPrincipal user, IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        return !DemoUserMatching.IsExemptAsDemo(user, DemoSignIn.IsOffered(configuration),
                DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]))
            && SignInHostSettings.LooserThanPolicy(services, countDemo: !IsDemoAdministrator(user)).Count > 0;
    }

    private static bool IsDemoAdministrator(ClaimsPrincipal user) =>
        string.Equals(user.FindFirst(ClaimTypes.Email)?.Value, DemoUserDefaults.AdminEmail, StringComparison.OrdinalIgnoreCase);
}
