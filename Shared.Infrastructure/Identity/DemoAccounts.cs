using Microsoft.AspNetCore.Identity;
using Modules.Records.Application.Common;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Whether an account, rather than a signed-in principal (<see cref="DemoUserMatching"/>), is one of the public demo's. The caller
/// asks first whether the host runs the demo: with it off a demo account is an ordinary one (roadmap 1.5, D16).
/// </summary>
internal static class DemoAccounts
{
    /// <summary>The shared demo account, by its configured e-mail, or a visitor's, by its claim.</summary>
    public static async Task<bool> IsDemoAsync(UserManager<ApplicationUser> users, ApplicationUser user, string demoEmail) =>
        DemoUserMatching.IsDemoEmail(user.Email, demoEmail)
        || DemoUserMatching.IsDemoEmail(user.UserName, demoEmail)
        || (await users.GetClaimsAsync(user)).Any(c => c.Type == DemoUserMatching.DemoVisitorClaimType);
}
