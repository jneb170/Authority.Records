using System.Linq.Expressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Setup;
using Modules.Records.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Identity.BannedPasswords;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Idempotent startup seeder for the public demo account.
/// Creates the demo jurisdiction, agency, the demo admin, the passwordless
/// public demo user (Supervisor by default), and a curated sample dataset
/// (<see cref="DemoDataset"/>) so the "Try the demo" experience has realistic
/// records to explore. Safe to run on every boot: every step checks for
/// existence before writing.
/// </summary>
public static class DemoSeeder
{
    /// <summary>The configuration key of the switch for the year of history (<see cref="SeedHistoryAsync"/>); off unless true.</summary>
    public const string HistoryEnabledConfigKey = "Demo:History:Enabled";

    /// <returns>Whether the sample records were written now, on a database that had none (the year of history is for that case).</returns>
    public static async Task<bool> SeedAsync(IServiceProvider services, ILogger logger)
    {
        var seededNow = false;
        try
        {
            await using var scope = services.CreateAsyncScope();
            var sp = scope.ServiceProvider;

            var authDb = sp.GetRequiredService<AuthDbContext>();
            var roleMgr = sp.GetRequiredService<RoleManager<IdentityRole>>();
            var userMgr = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var configuration = sp.GetRequiredService<IConfiguration>();

            await EnsureRoleAsync(roleMgr, RoleNames.Admin);
            await EnsureRoleAsync(roleMgr, DemoUserDefaults.Role);
            await EnsureRoleAsync(roleMgr, DemoUserDefaults.CaseRole);
            // The roles a visitor may choose, before anybody can: the sample people who hold them come later and may fail alone.
            foreach (var role in DemoVisitorRoles.All.Select(r => r.ProductRole).OfType<string>())
                await EnsureRoleAsync(roleMgr, role);

            // One-time cleanup: the demo user used to carry a read-only "Demo"
            // role enforced by a write guard. That concept is gone. Strip any
            // lingering "Demo" assignments and drop the role so it no longer
            // appears as assignable. Idempotent: no-ops once the role is gone.
            await RemoveLegacyDemoRoleAsync(roleMgr, userMgr);

            var jurisdiction = await EnsureJurisdictionAsync(authDb);
            var agency = await EnsureAgencyAsync(authDb, jurisdiction.Id);

            // The public demo account gets the Supervisor role when it is created,
            // or when it has no role at all (older builds seeded it role-less, which
            // left visitors on an empty screen). Any role an admin has since chosen
            // in /admin/users is left alone.
            var (demoUser, _) = await EnsureUserAsync(
                userMgr,
                email: DemoUserDefaults.Email,
                password: DemoUserDefaults.Password,
                firstName: DemoUserDefaults.FirstName,
                lastName: DemoUserDefaults.LastName,
                role: DemoUserDefaults.Role,
                roleOnlyIfNone: true,
                jurisdictionId: jurisdiction.Id,
                agencyId: agency.Id,
                // The published password passes only while this is the configured shared demo account (D16). When
                // Demo:LoginEmail names another account this one is ordinary, so a refusal must not stop the seeding.
                onRefusedPassword: codes => logger.LogWarning(
                    "The demo account {Email} is not the configured Demo:LoginEmail, so its published password does not meet " +
                    "the password rules ({Codes}); it was created with a generated password nobody knows.",
                    DemoUserDefaults.Email, codes));
            await EnsureUserAgencyAsync(authDb, demoUser.Id, agency.Id);
            await EnsureCaseRoleAsync(userMgr, authDb, demoUser);

            // The shared demo account's password is published, so lockout protects nothing and would
            // only let a stranger break the documented sign-in for everyone else. Real accounts,
            // including the demo admin, keep lockout. When Demo:LoginEmail names another account this one
            // is an ordinary account (no demo exemption, D16): it keeps lockout, and a published password it
            // still has is replaced (roadmap 1.5 PR 6a).
            var sharedDemoEmail = Modules.Records.Application.Common.DemoUserMatching.ResolveDemoEmail(
                configuration[Modules.Records.Application.Common.DemoUserMatching.LoginEmailConfigKey]);
            if (Modules.Records.Application.Common.DemoUserMatching.IsDemoEmail(DemoUserDefaults.Email, sharedDemoEmail))
            {
                if (await userMgr.GetLockoutEnabledAsync(demoUser))
                    await userMgr.SetLockoutEnabledAsync(demoUser, false);
            }
            else if (await MakeOrdinaryAsync(sp, demoUser, logger))
            {
                logger.LogWarning(
                    "The demo account {Email} is not the configured Demo:LoginEmail, so it is an ordinary account: its published " +
                    "password was replaced with a generated one nobody knows, and it keeps lockout.", DemoUserDefaults.Email);
            }

            // The demo admin is a real account (roadmap 1.5, D16): its configured password must pass the password rules. One
            // they refuse is not used; the account gets a generated one instead, with a warning, so the demo data is still
            // seeded rather than skipped.
            var configuredAdminPassword = configuration[DemoUserDefaults.AdminPasswordConfigKey];

            var (adminUser, generatedForRefusal) = await EnsureUserAsync(
                userMgr,
                email: DemoUserDefaults.AdminEmail,
                password: string.IsNullOrWhiteSpace(configuredAdminPassword) ? null : configuredAdminPassword,
                firstName: DemoUserDefaults.AdminFirstName,
                lastName: DemoUserDefaults.AdminLastName,
                role: RoleNames.Admin,
                roleOnlyIfNone: false,
                jurisdictionId: jurisdiction.Id,
                agencyId: agency.Id,
                onRefusedPassword: codes => logger.LogWarning(
                    "Demo:AdminPassword does not meet the password rules ({Codes}); the demo admin {Email} was created with a " +
                    "generated password nobody knows. Set Demo__AdminPassword to a password the rules accept to sign in as it.",
                    codes, DemoUserDefaults.AdminEmail));
            await EnsureUserAgencyAsync(authDb, adminUser.Id, agency.Id);
            // Just made with a generated password because the configured one was refused: already said so once.
            if (!generatedForRefusal)
                await SyncAdminPasswordAsync(userMgr, adminUser, configuredAdminPassword, logger);

            try
            {
                await DemoCases.EnsureInvestigatorsAsync(userMgr, roleMgr, authDb, jurisdiction.Id, agency.Id);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo investigators could not be created; cases can still be assigned to the demo users.");
            }

            try
            {
                await DemoOfficers.EnsureAccountsAsync(userMgr, roleMgr, authDb, jurisdiction.Id, agency.Id);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo officers could not be created; the seeded reports name the demo admin as their officer.");
            }

            try
            {
                await DemoRelease.EnsureClerkAsync(userMgr, roleMgr, authDb, jurisdiction.Id, agency.Id);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The demo records clerk could not be created; the seeded records requests are left out.");
            }

            try
            {
                await DemoEvidence.EnsureStaffAsync(userMgr, roleMgr, authDb, jurisdiction.Id, agency.Id);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The demo evidence technician or witness could not be created; the seeded evidence is left out.");
            }

            // Sample data is best-effort and isolated from identity setup —
            // failures here must not block sign-in.
            try
            {
                seededNow = await DemoDataset.SeedAsync(sp, adminUser, jurisdiction.Id, agency.Id, logger,
                    withHistory: sp.GetService<IConfiguration>()?.GetValue(HistoryEnabledConfigKey, false) ?? false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo sample record seeding failed; demo user can still sign in.");
            }

            // The nightly reset empties the records database and keeps the accounts one, so an agency a jurisdiction
            // admin set up on the demo (roadmap 1.26) has lost its settings: it gets its defaults again, on the
            // jurisdiction's state.
            try
            {
                await ApplyMissingAgencyDefaultsAsync(sp, authDb, jurisdiction, agency.Id, logger);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo: the defaults of the other agencies could not be applied.");
            }

            try
            {
                await DemoRegion.EnsureSettingsAsync(sp, jurisdiction.Id);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: the region's settings could not be applied.");
            }

            try
            {
                await DemoMaps.EnsureApiKeyAsync(sp);
            }
            catch (Exception ex)
            {
                // The type only: the exception of a failed save may carry what was being saved, and the key is never logged.
                logger.LogWarning("Demo: the maps key from {Setting} could not be saved ({Error}).",
                    DemoMaps.ApiKeyConfigKey, ex.GetType().Name);
            }

            logger.LogInformation(
                "Demo account ready: user={Email}, admin={AdminEmail}, agency={Agency}, jurisdiction={Jurisdiction}.",
                DemoUserDefaults.Email, DemoUserDefaults.AdminEmail, agency.Name, jurisdiction.Name);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Demo seeding failed; the Try-the-demo button will not work until this is resolved.");
        }

        return seededNow;
    }

    /// <summary>
    /// Writes the demo's year of history (demo sprint S-c): the incidents, arrests and cases of the year before the seeded weeks, so the
    /// reports have something to compare. Run it after the host is listening and only after <see cref="SeedAsync"/> seeded the sample
    /// records now: it takes minutes, longer than the deploy waits for the app to answer. Best-effort: a failure is logged.
    /// </summary>
    /// <param name="limit">Only the oldest this many incidents (tests); all of them when null.</param>
    /// <param name="renewSignIn">How often the seeder's sign-ins are renewed (tests); <see cref="DemoSeederSignIn.RenewalInterval"/> when null.</param>
    public static async Task SeedHistoryAsync(
        IServiceProvider services, ILogger logger, int? limit = null, TimeSpan? renewSignIn = null, CancellationToken stop = default)
    {
        try
        {
            // The seeder builds records across restrictions, as the system (roadmap 1.3, D19).
            using var system = SystemAccess.Begin();
            await using var scope = services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var admin = await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(DemoUserDefaults.AdminEmail);
            if (admin is null)
            {
                logger.LogWarning("Demo dataset: no demo admin to write the year of history as.");
                return;
            }

            await DemoDataset.SeedHistoryAsync(sp, admin, admin.JurisdictionId, admin.AgencyId, logger, limit, renewSignIn, stop);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not write the year of history.");
        }
    }

    /// <summary>
    /// Gives the shared demo account, and each demo visitor's account, the investigations supervisor role beside the
    /// patrol supervisor's (roadmap 1.3 PR 6): cases are screened, assigned and supervised by that role now, so the case
    /// screening the demo shows keeps working. The accounts live in the accounts database, which the nightly reset keeps, so
    /// those made before PR 6 get it here; a visitor made after copies the demo account's roles. Only an account that holds
    /// the demo account's role (<see cref="DemoUserDefaults.Role"/>): one an admin gave another role is left alone.
    /// </summary>
    private static async Task EnsureCaseRoleAsync(UserManager<ApplicationUser> userMgr, AuthDbContext authDb, ApplicationUser demoUser)
    {
        var visitorIds = await authDb.UserClaims.AsNoTracking()
            .Where(c => c.ClaimType == Modules.Records.Application.Common.DemoUserMatching.DemoVisitorClaimType)
            .Select(c => c.UserId)
            .Distinct()
            .ToListAsync();
        var accounts = new List<ApplicationUser> { demoUser };
        foreach (var id in visitorIds.Where(id => id != demoUser.Id))
            if (await userMgr.FindByIdAsync(id) is { } visitor)
                accounts.Add(visitor);

        foreach (var account in accounts)
            if (await userMgr.IsInRoleAsync(account, DemoUserDefaults.Role) && !await userMgr.IsInRoleAsync(account, DemoUserDefaults.CaseRole))
                await userMgr.AddToRoleAsync(account, DemoUserDefaults.CaseRole);
    }

    /// <summary>
    /// Applies the defaults (roadmap 1.26) to each active agency of the demo jurisdiction, other than the demo agency,
    /// that has no state stored: the jurisdiction's state and the default time zone. Writes only what is missing.
    /// Runs as the demo admin, whom <see cref="DemoDataset.SeedAsync"/> made the scope's user, so the change rows in those
    /// agencies' trails name the demo admin; it calls <see cref="AgencyDefaults"/> directly, outside the request pipeline,
    /// as the rest of the seeder does, because the demo admin does not hold the jurisdiction admin's setup permission.
    /// </summary>
    private static async Task ApplyMissingAgencyDefaultsAsync(
        IServiceProvider sp, AuthDbContext authDb, Jurisdiction jurisdiction, Guid demoAgencyId, ILogger logger)
    {
        var agencyIds = await authDb.Agencies.AsNoTracking()
            .Where(a => a.JurisdictionId == jurisdiction.Id && a.IsActive && a.Id != demoAgencyId)
            .Select(a => a.Id)
            .ToListAsync();
        if (agencyIds.Count == 0)
            return;

        var withState = await sp.GetRequiredService<AppDbContext>().AgencyConfigurations
            .IgnoreQueryFilters()
            .Where(c => c.JurisdictionId == jurisdiction.Id && c.Key == ConfigurationKeys.AgencyState)
            .Select(c => c.AgencyId)
            .ToListAsync();
        var state = UsStates.Normalize(jurisdiction.State) ?? ConfigurationKeys.DefaultAgencyState;
        foreach (var agencyId in agencyIds.Except(withState))
        {
            // A context of its own each (AppDbContext is transient), so one agency's failure leaves the others' to run.
            try
            {
                var applied = await AgencyDefaults.ApplyAsync(sp.GetRequiredService<AppDbContext>(), jurisdiction.Id, agencyId,
                    new AgencySetupChoices(state, ConfigurationKeys.DefaultTimeZoneId), newAgency: false, CancellationToken.None);
                logger.LogInformation("Demo: applied the defaults of agency {AgencyId} ({Settings} settings, {Picklists} picklists).",
                    agencyId, applied.SettingsWritten.Count, applied.PicklistsSeeded.Count);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo: the defaults of agency {AgencyId} could not be applied.", agencyId);
            }
        }
    }

    private static async Task EnsureRoleAsync(RoleManager<IdentityRole> roleMgr, string roleName)
    {
        if (!await roleMgr.RoleExistsAsync(roleName))
            await roleMgr.CreateAsync(new IdentityRole(roleName));
    }

    /// <summary>
    /// Removes the obsolete read-only "Demo" role: unassigns it from every user
    /// (the public demo account in particular) and deletes the role itself.
    /// Safe to call repeatedly — once the role is gone this is a no-op.
    /// </summary>
    private static async Task RemoveLegacyDemoRoleAsync(
        RoleManager<IdentityRole> roleMgr, UserManager<ApplicationUser> userMgr)
    {
        const string legacyDemoRole = "Demo";

        var role = await roleMgr.FindByNameAsync(legacyDemoRole);
        if (role is null) return;

        foreach (var user in await userMgr.GetUsersInRoleAsync(legacyDemoRole))
            await userMgr.RemoveFromRoleAsync(user, legacyDemoRole);

        await roleMgr.DeleteAsync(role);
    }

    private static async Task<Jurisdiction> EnsureJurisdictionAsync(AuthDbContext authDb)
    {
        var existing = await authDb.Jurisdictions
            .FirstOrDefaultAsync(j => j.Code == DemoUserDefaults.JurisdictionCode);
        if (existing is not null) return existing;

        var jurisdiction = Jurisdiction.Create(
            DemoUserDefaults.JurisdictionName,
            DemoUserDefaults.JurisdictionState,
            DemoUserDefaults.JurisdictionCode);
        authDb.Jurisdictions.Add(jurisdiction);
        await authDb.SaveChangesAsync();
        return jurisdiction;
    }

    private static async Task<Agency> EnsureAgencyAsync(AuthDbContext authDb, Guid jurisdictionId)
    {
        var existing = await authDb.Agencies
            .FirstOrDefaultAsync(a => a.JurisdictionId == jurisdictionId && a.Code == DemoUserDefaults.AgencyCode);
        if (existing is not null) return existing;

        var agency = Agency.Create(jurisdictionId, DemoUserDefaults.AgencyName, DemoUserDefaults.AgencyCode);
        authDb.Agencies.Add(agency);
        await authDb.SaveChangesAsync();
        return agency;
    }

    /// <param name="password">
    /// The new account's password; null for a generated one (<see cref="GenerateAcceptedPasswordAsync"/>).
    /// </param>
    /// <param name="onRefusedPassword">
    /// When given, a password the rules refuse is replaced by a generated one and this is told the refusal's codes, instead
    /// of the creation failing (roadmap 1.5 PR 6a): the demo admin, and the shared demo account when Demo:LoginEmail names
    /// another account, so the demo exemption (D16) does not cover it. Without it a refusal throws.
    /// </param>
    /// <returns>The account, and whether it was just made with a generated password because the given one was refused.</returns>
    private static async Task<(ApplicationUser User, bool GeneratedForRefusal)> EnsureUserAsync(
        UserManager<ApplicationUser> userMgr,
        string email,
        string? password,
        string firstName,
        string lastName,
        string? role,
        bool roleOnlyIfNone,
        Guid jurisdictionId,
        Guid agencyId,
        Action<string>? onRefusedPassword = null)
    {
        var existing = await userMgr.FindByEmailAsync(email);
        if (existing is not null)
        {
            // Repair tenant pointers in case agency/jurisdiction was re-seeded.
            // Password is intentionally not reset — admins may have changed it.
            if (existing.JurisdictionId != jurisdictionId || existing.AgencyId != agencyId)
            {
                existing.JurisdictionId = jurisdictionId;
                existing.AgencyId = agencyId;
                await userMgr.UpdateAsync(existing);
            }
            // Roles are only ensured, never removed — an admin may have changed
            // them in /admin/users. With roleOnlyIfNone the role is a default for
            // an account that has no role at all, not a requirement.
            if (role is not null && !await userMgr.IsInRoleAsync(existing, role))
            {
                var hasAnyRole = (await userMgr.GetRolesAsync(existing)).Count > 0;
                if (!roleOnlyIfNone || !hasAnyRole)
                    await userMgr.AddToRoleAsync(existing, role);
            }
            return (existing, false);
        }

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = firstName,
            LastName = lastName,
            IsActive = true,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
        };

        var generatedForRefusal = false;
        if (password is not null && onRefusedPassword is not null && await RefusalAsync(userMgr, user, password) is { } refusal)
        {
            generatedForRefusal = true;
            onRefusedPassword(refusal);
            password = null;
        }

        password ??= await GenerateAcceptedPasswordAsync(userMgr, user);
        var create = await userMgr.CreateAsync(user, password);
        if (!create.Succeeded)
            throw new InvalidOperationException(
                $"Could not create user '{email}': " + string.Join("; ", create.Errors.Select(e => e.Description)));

        if (role is not null)
            await userMgr.AddToRoleAsync(user, role);
        return ((await userMgr.FindByEmailAsync(email))!, generatedForRefusal);
    }

    private static async Task EnsureUserAgencyAsync(AuthDbContext authDb, string userId, Guid agencyId)
    {
        var exists = await authDb.UserAgencies.AnyAsync(ua => ua.UserId == userId && ua.AgencyId == agencyId);
        if (exists) return;

        authDb.UserAgencies.Add(ApplicationUserAgency.Create(userId, agencyId));
        await authDb.SaveChangesAsync();
    }

    /// <summary>
    /// Keeps the demo admin's password out of source control and inside the password rules (roadmap 1.5 PR 6a). Checked on
    /// every start:
    /// <list type="bullet">
    /// <item>A <c>Demo:AdminPassword</c> the rules accept: the account's password follows it.</item>
    /// <item>One they refuse is never the working password: if the account has it (set before the rules), or a password this
    /// repository published (<see cref="BannedPasswordList.PublishedHere"/>, the legacy default among them), the account
    /// gets a generated password; otherwise its password is left as it is. A warning either way, on every start.</item>
    /// <item>None configured: an account still on a published password gets a generated one, so the account can only be
    /// used after an operator sets the config value.</item>
    /// </list>
    /// Never throws: the demo data is seeded whatever happens here.
    /// </summary>
    private static async Task SyncAdminPasswordAsync(
        UserManager<ApplicationUser> userMgr,
        ApplicationUser admin,
        string? configuredPassword,
        ILogger logger)
    {
        var configured = string.IsNullOrWhiteSpace(configuredPassword) ? null : configuredPassword;
        if (configured is not null)
        {
            if (await RefusalAsync(userMgr, admin, configured) is not { } refusal)
            {
                if (!await userMgr.CheckPasswordAsync(admin, configured)
                    && await ReplacePasswordAsync(userMgr, admin, configured, logger))
                    logger.LogInformation("Demo admin password for {Email} updated from Demo:AdminPassword.", admin.Email);
                await ClearForcedChangeAsync(userMgr, admin, logger);
                return;
            }

            if (await HasPublishedPasswordAsync(userMgr, admin, configured))
            {
                if (await ReplacePasswordAsync(userMgr, admin, await GenerateAcceptedPasswordAsync(userMgr, admin), logger))
                    logger.LogWarning(
                        "Demo:AdminPassword does not meet the password rules ({Codes}); the demo admin {Email} had it, or another " +
                        "published password, and was given a generated password nobody knows. Set Demo__AdminPassword to a " +
                        "password the rules accept to sign in as it.", refusal, admin.Email);
                return;
            }

            logger.LogWarning(
                "Demo:AdminPassword does not meet the password rules ({Codes}); the demo admin password was not changed.", refusal);
            return;
        }

        if (await HasPublishedPasswordAsync(userMgr, admin, null)
            && await ReplacePasswordAsync(userMgr, admin, await GenerateAcceptedPasswordAsync(userMgr, admin), logger))
            logger.LogInformation(
                "Replaced the demo admin's published password with a random one. Set Demo__AdminPassword to sign in as {Email}.",
                admin.Email);
    }

    /// <summary>
    /// For the start of a host that does not run the demo (<c>Demo:Enabled</c> off), where an earlier run of it may have left accounts
    /// and sessions that have no exemption any more (roadmap 1.5, D16): every session the demo button opened ends, the shared account
    /// gets lockout back, and it and the demo administrator get a generated password in place of a published one, which ends their
    /// sessions. Does nothing where the demo never ran. Never throws: each step that fails is logged, and tried again at the next start.
    /// </summary>
    public static async Task RetireAsync(IServiceProvider services, ILogger logger)
    {
        // Nobody gave a password for one, so its holder could otherwise set up a second factor of their own and stay until the
        // session's limit. The methods begin with the button's where the holder has proved a second factor since.
        await StepAsync("the sessions its button opened could not be ended", sp => EndSessionsAsync(sp, logger,
            s => s.AuthenticationMethods == SessionMethods.Demo || s.AuthenticationMethods.StartsWith(SessionMethods.Demo + " "),
            "the demo is switched off"));
        await StepAsync("its shared account could not be made an ordinary one", async sp =>
        {
            var userMgr = sp.GetRequiredService<UserManager<ApplicationUser>>();
            if (await userMgr.FindByEmailAsync(DemoUserDefaults.Email) is { } account && await MakeOrdinaryAsync(sp, account, logger))
                logger.LogWarning(
                    "The demo is off, so the demo account {Email} is an ordinary account: its published password was replaced with a " +
                    "generated one nobody knows, and it keeps lockout.", DemoUserDefaults.Email);
        });
        await StepAsync("its administrator's password could not be checked", async sp =>
        {
            var userMgr = sp.GetRequiredService<UserManager<ApplicationUser>>();
            if (await userMgr.FindByEmailAsync(DemoUserDefaults.AdminEmail) is { } admin
                && await HasPublishedPasswordAsync(userMgr, admin, null)
                && await ReplacePublishedPasswordAsync(sp, admin, logger))
                logger.LogWarning(
                    "The demo is off, and the demo administrator {Email} still had a published password: it was replaced with a " +
                    "generated one nobody knows.", DemoUserDefaults.AdminEmail);
        });

        async Task StepAsync(string failure, Func<IServiceProvider, Task> step)
        {
            try
            {
                await using var scope = services.CreateAsyncScope();
                await step(scope.ServiceProvider);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "The demo is off, but {Failure}.", failure);
            }
        }
    }

    /// <summary>Ends every open session that is one of <paramref name="which"/>, each with its row. One that fails stops no other.</summary>
    private static async Task EndSessionsAsync(
        IServiceProvider services, ILogger logger, Expression<Func<UserSession, bool>> which, string why)
    {
        var open = await services.GetRequiredService<AuthDbContext>().UserSessions.AsNoTracking()
            .Where(s => s.EndedUtc == null)
            .Where(which)
            .OrderBy(s => s.Id)
            .Select(s => s.Id)
            .ToListAsync();
        var sessions = services.GetRequiredService<ISessionStore>();
        var audit = services.GetRequiredService<SignInAuditRecorder>();
        foreach (var id in open)
        {
            try
            {
                if (await sessions.EndAsync(id, SessionEndReasons.Revoked) && await sessions.ReadAsync(id) is { } session)
                    await audit.RecordAsync(AuthenticationActions.SessionRevoked, nameof(DemoSeeder), session,
                        $"Session ended by the server: {why}.");
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "A session could not be ended, though {Why}.", why);
            }
        }
    }

    /// <summary>
    /// Gives the shared demo account lockout, and a generated password if it still has the published one.
    /// </summary>
    /// <returns>Whether its password was replaced.</returns>
    private static async Task<bool> MakeOrdinaryAsync(IServiceProvider services, ApplicationUser account, ILogger logger)
    {
        var userMgr = services.GetRequiredService<UserManager<ApplicationUser>>();
        if (!await userMgr.GetLockoutEnabledAsync(account))
            await userMgr.SetLockoutEnabledAsync(account, true);
        return await userMgr.CheckPasswordAsync(account, DemoUserDefaults.Password)
            && await ReplacePublishedPasswordAsync(services, account, logger);
    }

    /// <summary>
    /// Gives <paramref name="account"/> a generated password in place of one anybody can read, and ends its sessions first: whoever
    /// opened one with that password could otherwise set up a second factor of their own and stay, as with the demo button's.
    /// </summary>
    private static async Task<bool> ReplacePublishedPasswordAsync(IServiceProvider services, ApplicationUser account, ILogger logger)
    {
        await EndSessionsAsync(services, logger, s => s.UserId == account.Id, "its account had a password this project published");
        var userMgr = services.GetRequiredService<UserManager<ApplicationUser>>();
        return await ReplacePasswordAsync(userMgr, account, await GenerateAcceptedPasswordAsync(userMgr, account), logger);
    }

    /// <summary>
    /// Whether <paramref name="user"/>'s password is <paramref name="refused"/> (a configured password the rules refuse) or
    /// one this repository published, which anyone can read.
    /// </summary>
    private static async Task<bool> HasPublishedPasswordAsync(UserManager<ApplicationUser> userMgr, ApplicationUser user, string? refused)
    {
        IEnumerable<string> candidates = [.. BannedPasswordList.PublishedHere, DemoUserDefaults.LegacyAdminPassword];
        if (refused is not null)
            candidates = candidates.Prepend(refused);
        foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
            if (await userMgr.CheckPasswordAsync(user, candidate))
                return true;
        return false;
    }

    /// <summary>
    /// Sets <paramref name="user"/>'s password in one save (a reset validates before it writes), so a refusal leaves the old
    /// one in place rather than none; false, with a warning, when it is refused.
    /// </summary>
    private static async Task<bool> ReplacePasswordAsync(
        UserManager<ApplicationUser> userMgr, ApplicationUser user, string password, ILogger logger)
    {
        var token = await userMgr.GeneratePasswordResetTokenAsync(user);
        var result = await userMgr.ResetPasswordAsync(user, token, password);
        if (result.Succeeded)
            return true;
        logger.LogWarning("The password of {Email} could not be set ({Codes}); it was not changed.",
            user.Email, string.Join(", ", result.Errors.Select(e => e.Code)));
        return false;
    }

    /// <summary>
    /// The codes of every password rule that refuses <paramref name="password"/> for <paramref name="user"/>, joined; null
    /// when every rule accepts it. Codes only: a description could tell more about the password than a log should.
    /// </summary>
    private static async Task<string?> RefusalAsync(UserManager<ApplicationUser> userMgr, ApplicationUser user, string password)
    {
        var codes = new List<string>();
        foreach (var validator in userMgr.PasswordValidators)
        {
            var check = await validator.ValidateAsync(userMgr, user, password);
            if (!check.Succeeded)
                codes.AddRange(check.Errors.Select(e => e.Code));
        }

        return codes.Count == 0 ? null : string.Join(", ", codes.Distinct());
    }

    /// <summary>
    /// While the demo runs, the administrator's password follows <c>Demo:AdminPassword</c> (roadmap 1.5, D16), so a forced
    /// change an administrator's reset left on it (PR 6b-1: a temporary password, now replaced by the configured one) goes
    /// too: otherwise the configured password would sign in only to <c>/account/set-password</c>, and after 7 days not at all.
    /// Never throws.
    /// </summary>
    private static async Task ClearForcedChangeAsync(UserManager<ApplicationUser> userMgr, ApplicationUser admin, ILogger logger)
    {
        if (admin.PasswordChangeRequired is null && admin.TemporaryPasswordExpiresUtc is null)
            return;
        try
        {
            admin.PasswordChangeRequired = null;
            admin.TemporaryPasswordExpiresUtc = null;
            var result = await userMgr.UpdateAsync(admin);
            if (!result.Succeeded)
                logger.LogWarning("The demo admin's forced password change could not be cleared: {Errors}",
                    string.Join("; ", result.Errors.Select(e => e.Code)));
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "The demo admin's forced password change could not be cleared.");
        }
    }

    /// <summary>
    /// A random password the rules accept for <paramref name="user"/>: 64 characters, the longest minimum any agency may set
    /// (<see cref="ConfigurationKeys.MaxPasswordMinimumLength"/>), drawn again in the rare case that one happens to contain a
    /// context word such as "demo".
    /// </summary>
    private static async Task<string> GenerateAcceptedPasswordAsync(UserManager<ApplicationUser> userMgr, ApplicationUser user)
    {
        const int attempts = 20;
        for (var attempt = 1; ; attempt++)
        {
            var candidate = GenerateUnguessablePassword();
            if (attempt == attempts || await RefusalAsync(userMgr, user, candidate) is null)
                return candidate;
        }
    }

    /// <summary>A random password of <see cref="ConfigurationKeys.MaxPasswordMinimumLength"/> characters.</summary>
    private static string GenerateUnguessablePassword()
        => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(ConfigurationKeys.MaxPasswordMinimumLength * 3 / 4));
}
