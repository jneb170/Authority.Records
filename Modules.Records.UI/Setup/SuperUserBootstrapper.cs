using Modules.Records.Application.Abstractions;
using Microsoft.AspNetCore.Identity;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Setup;

/// <summary>
/// Idempotent creation of the standard role set on every start, and opt-in creation of the
/// first Super user on a fresh production database (development uses the seeding in
/// Program.cs instead).
/// <para>
/// The Super user step runs only when both <c>Bootstrap:SuperUserEmail</c> and <c>Bootstrap:SuperUserPassword</c>
/// are configured (e.g. <c>Bootstrap__SuperUserEmail</c> / <c>Bootstrap__SuperUserPassword</c>
/// in the host's app.env). Once any user holds the Super role it does nothing, so it never
/// resets a password or creates a second account; remove the settings after first sign-in.
/// </para>
/// <para>
/// The configured password is temporary (roadmap 1.5, D14; CJIS IA-5 e): it sits in a file on the host, so the Super must
/// choose their own at the first sign-in, within 7 days. If those 7 days pass before anyone signs in, a start with the same
/// settings gives the configured password 7 more days (it still opens only the page that replaces it), since no other
/// account can reset a Super's password.
/// </para>
/// </summary>
public static class SuperUserBootstrapper
{
    public const string EmailConfigKey = "Bootstrap:SuperUserEmail";
    public const string PasswordConfigKey = "Bootstrap:SuperUserPassword";

    /// <summary>Roles the admin UI can assign; it lists whatever roles exist in the database.</summary>
    public static readonly IReadOnlyList<string> StandardRoles = RoleNames.All;

    /// <summary>Best-effort: failures are logged and never block startup.</summary>
    public static async Task RunAsync(IServiceProvider services, IConfiguration configuration, ILogger logger)
    {
        try
        {
            await BootstrapAsync(services, configuration, logger);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Super user bootstrap failed.");
        }
    }

    private static async Task BootstrapAsync(IServiceProvider services, IConfiguration configuration, ILogger logger)
    {
        await using var scope = services.CreateAsyncScope();
        var roleMgr = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

        // Roles are ensured on every start, not only on first bootstrap, so a role added in a
        // later release reaches databases that were set up before it existed.
        foreach (var role in StandardRoles)
        {
            if (!await roleMgr.RoleExistsAsync(role))
                await roleMgr.CreateAsync(new IdentityRole(role));
        }

        var email = configuration[EmailConfigKey];
        var password = configuration[PasswordConfigKey];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            return;

        var userMgr = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var now = (scope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow().UtcDateTime;

        if ((await userMgr.GetUsersInRoleAsync(RoleNames.Super)).Count > 0)
        {
            await RenewExpiredAsync(userMgr, email, password, now, logger);
            logger.LogInformation(
                "A Super user already exists; skipping bootstrap. The Bootstrap__* settings can be removed.");
            return;
        }

        var user = await userMgr.FindByEmailAsync(email);
        var existed = user is not null;
        if (user is null)
        {
            user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                FirstName = "System",
                LastName = "Super",
                IsActive = true,
            };

            // Roadmap 1.5 (D14): on create only. A configured password is a default authenticator (IA-5 e).
            TemporaryPasswords.Mark(user, now);
            var created = await userMgr.CreateAsync(user, password);
            if (!created.Succeeded)
            {
                logger.LogError(
                    "Super user bootstrap failed: {Errors}",
                    string.Join("; ", created.Errors.Select(e => e.Description)));
                return;
            }
        }

        var added = await userMgr.AddToRoleAsync(user, RoleNames.Super);
        if (!added.Succeeded)
        {
            logger.LogError(
                "Super user bootstrap could not assign the Super role: {Errors}",
                string.Join("; ", added.Errors.Select(e => e.Description)));
            return;
        }

        logger.LogWarning(
            "Bootstrapped Super user {Email}. Sign in and choose a new password within 7 days, then remove the Bootstrap__* settings.", email);

        // A Super user works in no agency, so LastAdministratorRule counts them as nobody's administrator; it is not asked here.
        if (existed)
            logger.LogWarning(
                "The account of {Email} existed already and is a Super user now, who is not counted as an administrator of an agency. "
                + "Make sure each agency they administered has another.", email);
    }

    /// <summary>
    /// The bootstrapped Super whose configured, temporary password expired before anyone signed in with it: 7 more days for
    /// the same password, only while the settings still name it and it is still right, so nothing an operator had not already
    /// configured starts working.
    /// </summary>
    private static async Task RenewExpiredAsync(
        UserManager<ApplicationUser> userMgr, string email, string password, DateTime now, ILogger logger)
    {
        var user = await userMgr.FindByEmailAsync(email);
        if (user is null || !TemporaryPasswords.HasExpired(user, now)
            || !await userMgr.IsInRoleAsync(user, RoleNames.Super) || !await userMgr.CheckPasswordAsync(user, password))
            return;

        TemporaryPasswords.Mark(user, now);
        var renewed = await userMgr.UpdateAsync(user);
        if (renewed.Succeeded)
            logger.LogWarning(
                "The bootstrapped Super user {Email}'s temporary password had expired; it works for 7 more days. Sign in and choose a new password.",
                email);
        else
            logger.LogError("The bootstrapped Super user's expired temporary password could not be renewed: {Errors}",
                string.Join("; ", renewed.Errors.Select(e => e.Code)));
    }
}
