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
/// </summary>
public static class SuperUserBootstrapper
{
    public const string EmailConfigKey = "Bootstrap:SuperUserEmail";
    public const string PasswordConfigKey = "Bootstrap:SuperUserPassword";

    /// <summary>Roles the admin UI can assign; it lists whatever roles exist in the database.</summary>
    public static readonly IReadOnlyList<string> StandardRoles =
        ["Super", "Admin", "Supervisor", "Officer", "Investigator", "Dispatcher", "Records"];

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

        if ((await userMgr.GetUsersInRoleAsync("Super")).Count > 0)
        {
            logger.LogInformation(
                "A Super user already exists; skipping bootstrap. The Bootstrap__* settings can be removed.");
            return;
        }

        var user = await userMgr.FindByEmailAsync(email);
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

            var created = await userMgr.CreateAsync(user, password);
            if (!created.Succeeded)
            {
                logger.LogError(
                    "Super user bootstrap failed: {Errors}",
                    string.Join("; ", created.Errors.Select(e => e.Description)));
                return;
            }
        }

        var added = await userMgr.AddToRoleAsync(user, "Super");
        if (!added.Succeeded)
        {
            logger.LogError(
                "Super user bootstrap could not assign the Super role: {Errors}",
                string.Join("; ", added.Errors.Select(e => e.Description)));
            return;
        }

        logger.LogWarning(
            "Bootstrapped Super user {Email}. Sign in, then remove the Bootstrap__* settings.", email);
    }
}
