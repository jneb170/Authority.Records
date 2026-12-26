using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Modules.Records.Application.Common;
using Modules.Records.Application.Roles;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Services;

/// <summary>
/// User administration. Every call reads and writes through an accounts context of its own
/// (<see cref="AccountsContextLease"/>), never the circuit's: the layout's agency context and the page both call in at
/// once, and on one shared context the second call threw (roadmap 1.6D). Within a call, the user manager and the context
/// are the lease's pair, so a user's stamp, roles and agencies are written on one context, in the order each method
/// gives (each its own save, not one transaction, as before). The caller is read through <see cref="UserAdministrationCaller"/>
/// alone: the circuit's authentication state in a circuit, the request's user on <c>/api</c> (classic B1a).
/// </summary>
public sealed class UserManagementService(
    IServiceScopeFactory serviceScopeFactory,
    IConfiguration configuration,
    UserAdministrationCaller callerResolver,
    IAuditOrigin auditOrigin,
    ILogger<UserManagementService> logger) : IUserManagementService
{
    /// <summary>Returned when an agency admin acts on a user or agency outside their own agencies (#118).</summary>
    public const string OutsideYourAgencies =
        "You can only manage users and agencies in your own agencies.";

    private readonly string _demoEmail = DemoUserMatching.ResolveDemoEmail(configuration[DemoUserMatching.LoginEmailConfigKey]);

    public async Task<bool> IsDemoAccountAsync(string userId)
    {
        await using var accounts = AccountsContextLease.Create(serviceScopeFactory);
        var user = await accounts.Users.FindByIdAsync(userId);
        return user is not null && await IsDemoAccountAsync(accounts, user);
    }

    private async Task<bool> IsDemoAccountAsync(AccountsContextLease accounts, ApplicationUser user)
        => DemoUserMatching.IsDemoEmail(user.Email, _demoEmail)
           || DemoUserMatching.IsDemoEmail(user.UserName, _demoEmail)
           || (await accounts.Users.GetClaimsAsync(user)).Any(c => c.Type == DemoUserMatching.DemoVisitorClaimType);

    public async Task<List<UserDto>> GetAllAsync()
    {
        using var scope = serviceScopeFactory.CreateScope();
        var readDb = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        var users = await readDb.Users
            .AsNoTracking()
            .OrderBy(u => u.LastName).ThenBy(u => u.FirstName)
            .ToListAsync();

        return await BuildUserDtosAsync(readDb, users);
    }

    public async Task<List<UserDto>> GetByJurisdictionAsync(Guid jurisdictionId)
    {
        using var scope = serviceScopeFactory.CreateScope();
        var readDb = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        var users = await readDb.Users
            .AsNoTracking()
            .Where(u => u.JurisdictionId == jurisdictionId)
            .OrderBy(u => u.LastName).ThenBy(u => u.FirstName)
            .ToListAsync();

        return await BuildUserDtosAsync(readDb, users);
    }

    public async Task<List<UserDto>> GetManageableUsersAsync(Guid jurisdictionId)
    {
        await using var accounts = AccountsContextLease.Create(serviceScopeFactory);
        var callerAgencies = await GetCallerAgencyIdsAsync(accounts);
        if (callerAgencies is null)
            return await GetByJurisdictionAsync(jurisdictionId);

        using var scope = serviceScopeFactory.CreateScope();
        var readDb = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        var assignedUserIds = readDb.UserAgencies
            .Where(ua => callerAgencies.Contains(ua.AgencyId))
            .Select(ua => ua.UserId);

        var users = await readDb.Users
            .AsNoTracking()
            .Where(u => u.JurisdictionId == jurisdictionId)
            .Where(u => callerAgencies.Contains(u.AgencyId) || assignedUserIds.Contains(u.Id))
            .OrderBy(u => u.LastName).ThenBy(u => u.FirstName)
            .ToListAsync();

        return await BuildUserDtosAsync(readDb, users);
    }

    public async Task<IReadOnlySet<Guid>?> GetManageableAgencyIdsAsync()
    {
        await using var accounts = AccountsContextLease.Create(serviceScopeFactory);
        return await GetCallerReachAsync(accounts);
    }

    /// <summary>
    /// The caller's agencies, or null when the caller is a Super user, who manages every
    /// jurisdiction and is not limited to agencies.
    /// </summary>
    private async Task<HashSet<Guid>?> GetCallerAgencyIdsAsync(AccountsContextLease accounts)
    {
        // Read through the caller resolver, the service's one reading of its caller (classic B1a): the circuit's state in a
        // circuit, the request's user on /api.
        var caller = await callerResolver.GetAsync();
        if (caller.IsInRole(AgencyMembership.SuperRole))
            return null;

        var callerId = caller.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return string.IsNullOrEmpty(callerId)
            ? []
            : await AgencyMembership.GetAgencyIdsAsync(accounts.Context, callerId);
    }

    /// <summary>
    /// The agencies user administration reaches for the caller: those of their agencies where their roles, as stored, grant
    /// <c>admin.users</c> (the owner's ruling of 13 December, Q1, #702; <see cref="UserRoleAssignmentRule.Reach"/>), or null
    /// for a Super user. Every administration path reads it: the users one manages, each user's routes, the agencies one may
    /// grant, account takeover and the D37 grant check. (<see cref="GetManageableUsersAsync"/> keeps every agency the caller
    /// belongs to, for the classic audit log's user filter; the requests' list narrows it to this reach.)
    /// </summary>
    private async Task<HashSet<Guid>?> GetCallerReachAsync(AccountsContextLease accounts)
    {
        var agencies = await GetCallerAgencyIdsAsync(accounts);
        if (agencies is null || agencies.Count == 0)
            return agencies;

        using var scope = serviceScopeFactory.CreateScope();
        var rolePermissions = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();
        return UserRoleAssignmentRule.Reach(rolePermissions, Organization(scope), await GetCallerAccountAsync(scope)).ToHashSet();
    }

    /// <summary>
    /// A Super user's turn to change an account (<see cref="LastAdministratorRule"/>), in the user's agencies and
    /// <paramref name="andIn"/>; null inside a request, which holds it already and has asked the rule, whoever sent it (an account may be
    /// Super and an agency's administrator at once, and a turn is not re-entrant), and for an agency administrator. A turn not had in
    /// time is the refusal instead, which the Super pages show.
    /// </summary>
    private async Task<(IAsyncDisposable? Turn, IdentityResult? Refused)> EnterAsSuperAsync(
        AccountsContextLease accounts, string userId, IEnumerable<Guid> andIn)
    {
        if (AdminCallAuditRecorder.InsideRequest || !Guid.TryParse(userId, out var id) || await GetCallerAgencyIdsAsync(accounts) is not null)
            return (null, null);
        using var scope = serviceScopeFactory.CreateScope();
        try
        {
            return (await scope.ServiceProvider.GetRequiredService<LastAdministratorRule>()
                .EnterForUserAsync(id, andIn, CancellationToken.None), null);
        }
        catch (AccessChangeBusyException busy)
        {
            return (null, IdentityResult.Failed(new IdentityError { Code = "AccessChangeBusy", Description = busy.Message }));
        }
    }

    /// <summary>
    /// The refusal of a change that leaves one of the user's agencies with no administrator (<see cref="LastAdministratorRule"/>),
    /// or null: from the account as stored to what <paramref name="change"/> makes of it, null when it is deleted.
    /// </summary>
    private async Task<IdentityResult?> LastAdministratorRefusalAsync(string userId, Func<UserRoleAccount, UserRoleAccount?> change)
    {
        using var scope = serviceScopeFactory.CreateScope();
        if (!Guid.TryParse(userId, out var id)
            || await scope.ServiceProvider.GetRequiredService<IUserRoleStore>().FindAsync(id) is not { } before)
            return null;
        try
        {
            await scope.ServiceProvider.GetRequiredService<LastAdministratorRule>()
                .ThrowIfLeftWithoutAsync(before, change(before), CancellationToken.None);
            return null;
        }
        catch (LastAdministratorRefusedException refused)
        {
            return IdentityResult.Failed(new IdentityError { Code = LastAdministratorRule.Code, Description = refused.Message });
        }
    }

    /// <summary>The refusal of a role change an agency administrator sent to the service rather than the role writer.</summary>
    private static IdentityResult RolesThroughRequest() =>
        IdentityResult.Failed(new IdentityError
        {
            Code = "RolesThroughRequest",
            Description = "Roles are given and taken away through the role writer (SetUserRolesCommand), not here.",
        });

    private static IdentityResult Refused() =>
        IdentityResult.Failed(new IdentityError { Code = "OutsideAgency", Description = OutsideYourAgencies });

    /// <summary>
    /// The refusal of giving each role in its agency (roadmap 1.3, D37, <see cref="UserRoleAssignmentRule"/>), or null
    /// when the caller holds, in each of those agencies, every permission the role grants there: here, the roles a user
    /// already holds in an agency added to them (a role itself is given through <c>UserRoleAssignment</c>, 1.3 PR 7b).
    /// </summary>
    private async Task<IdentityResult?> RoleGrantRefusalAsync(IReadOnlySet<Guid> callerAgencies, IEnumerable<(string Role, Guid AgencyId)> grants)
    {
        var list = grants.ToList();
        if (list.Count == 0)
            return null;

        // Resolved per call, in a scope of its own, as every lookup of this service is: it takes no context of its own.
        using var scope = serviceScopeFactory.CreateScope();
        var rolePermissions = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();
        var organization = Organization(scope);
        var refusal = UserRoleAssignmentRule.Refusal(
            rolePermissions, organization, await GetCallerAccountAsync(scope), callerAgencies, list, RoleDays.ForGood(organization));
        return refusal is null
            ? null
            : IdentityResult.Failed(new IdentityError { Code = UserRoleAssignmentRule.RoleNotHeldCode, Description = refusal });
    }

    public async Task<UserDto?> GetByIdAsync(string userId)
    {
        using var scope = serviceScopeFactory.CreateScope();
        var readDb = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        var u = await readDb.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == userId);

        if (u is null) return null;

        var roles = await readDb.UserRoles
            .Where(ur => ur.UserId == userId)
            .Join(
                readDb.Roles,
                userRole => userRole.RoleId,
                role => role.Id,
                (userRole, role) => role.Name ?? string.Empty)
            .Where(roleName => roleName.Length > 0)
            .ToListAsync();

        var agencyIds = await readDb.UserAgencies
            .Where(ua => ua.UserId == u.Id)
            .Select(ua => ua.AgencyId)
            .ToListAsync();

        return ToDto(u, roles, agencyIds);
    }

    /// <summary>
    /// The caller's account as stored, not as their sign-in or open circuit remembers it, so an administrator whose
    /// roles were just taken away cannot keep giving them from an open tab (D37); null, who holds nothing, when there is none.
    /// </summary>
    private async Task<UserRoleAccount?> GetCallerAccountAsync(IServiceScope scope) =>
        Guid.TryParse(await GetCallerIdAsync(), out var callerId)
            ? await scope.ServiceProvider.GetRequiredService<IUserRoleStore>().FindAsync(callerId)
            : null;

    /// <summary>The agencies' days, which a role's dates are read against (roadmap 1.3R PR 5b).</summary>
    private static IUserOrganization Organization(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<IUserOrganization>();

    /// <summary>
    /// Stops, for the accounts context's next save, what is assigned to the user for dates in <paramref name="agencies"/>, or in
    /// every agency when null (roadmap 1.3R, R29; <see cref="RoleAssignments.WithdrawAllAsync"/>), and takes away what those agencies
    /// say of them (<see cref="UserAffiliations.RemoveAllAsync"/>).
    /// </summary>
    private async Task WithdrawFromAgenciesAsync(AccountsContextLease accounts, string userId, IReadOnlyCollection<Guid>? agencies)
    {
        using var scope = serviceScopeFactory.CreateScope();
        await RoleAssignments.WithdrawAllAsync(accounts.Context, userId, agencies, Organization(scope).TodayIn,
            scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>().NameOf,
            Guid.TryParse(await GetCallerIdAsync(), out var callerId) ? callerId : Guid.Empty, Now(accounts));
        await UserAffiliations.RemoveAllAsync(accounts.Context, userId, agencies);
    }

    /// <summary>
    /// The refusal of resetting the sign-in of <paramref name="user"/> (password, authenticator app, or the email a
    /// reset goes to), or null: it lets the caller act as them, so the caller must hold, in each of the user's agencies,
    /// every permission the user's roles grant there (D37, <see cref="UserRoleAssignmentRule.RefusesAccountTakeover"/>).
    /// Super, outside every agency, is not limited; nor is a user resetting their own.
    /// </summary>
    private async Task<IdentityResult?> AccountTakeoverRefusalAsync(AccountsContextLease accounts, ApplicationUser user)
    {
        var callerAgencies = await GetCallerReachAsync(accounts);
        if (callerAgencies is null || user.Id == await GetCallerIdAsync())
            return null;

        using var scope = serviceScopeFactory.CreateScope();
        var target = Guid.TryParse(user.Id, out var userId)
            ? await scope.ServiceProvider.GetRequiredService<IUserRoleStore>().FindAsync(userId)
            : null;
        // Gone meanwhile: there is no sign-in to reset.
        if (target is null)
            return Refused();
        var rolePermissions = scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>();
        var organization = Organization(scope);
        if (UserRoleAssignmentRule.RefusesAccountTakeover(
                rolePermissions, organization, await GetCallerAccountAsync(scope), callerAgencies, target))
            return IdentityResult.Failed(new IdentityError
            {
                Code = UserRoleAssignmentRule.AccountTakeoverCode,
                Description = UserRoleAssignmentRule.AccountTakeover,
            });

        // The takeover rule leaves restricted access out, as giving a role does (D27): the administrator who resets a
        // supervisor's password need not see juvenile records. But the reset lets them sign in as someone who does, so
        // under D27's Warn mode it is recorded as a grant is, before the reset, and refused when it cannot be recorded.
        return await AuditRestrictedAccessGivenAsync(user.Id, UserRoleAssignmentRule.HeldBy(target, organization), RestrictedAccessGrant.SignInReset);
    }

    /// <summary>
    /// A user with no home agency (a jurisdiction admin, roadmap 1.26) is managed by Super users only (D37): they are a
    /// member of every agency they set up, so an agency's own administrator would otherwise share an agency with them
    /// and could reset, edit or delete a more privileged account.
    /// </summary>
    private async Task<IdentityResult?> SuperOnlyRefusalAsync(AccountsContextLease accounts, ApplicationUser user) =>
        user.AgencyId == Guid.Empty && await GetCallerAgencyIdsAsync(accounts) is not null
            ? IdentityResult.Failed(new IdentityError
            {
                Code = UserRoleAssignmentRule.ManagedBySuperOnlyCode,
                Description = UserRoleAssignmentRule.ManagedBySuperOnly,
            })
            : null;

    private static IdentityResult? UnknownRoleRefusal(IEnumerable<string> roles) =>
        UserRoleAssignmentRule.UnknownRoles(roles) is { Count: > 0 } unknown
            ? IdentityResult.Failed(new IdentityError
            {
                Code = UserRoleAssignmentRule.UnknownRoleCode,
                Description = $"These are not roles a user can be given: {string.Join(", ", unknown)}.",
            })
            : null;

    /// <summary>
    /// The warning row of restricted access given under D27's Warn mode, written before anything is saved
    /// (<see cref="RestrictedAccessGivenAudit"/>, the one copy the role writes of 1.3 PR 7b use too); a refusal when it
    /// cannot be written, or when an agency enforces the separation of user administration from restricted access (1.3 PR 7c).
    /// </summary>
    private async Task<IdentityResult?> AuditRestrictedAccessGivenAsync(
        string targetUserId, IReadOnlyCollection<(string Role, Guid AgencyId)> grants,
        RestrictedAccessGrant kind = RestrictedAccessGrant.RoleGiven)
    {
        if (grants.Count == 0)
            return null;

        var caller = await callerResolver.GetAsync();
        using var scope = serviceScopeFactory.CreateScope();
        var refusal = await RestrictedAccessGivenAudit.WriteAsync(
            scope.ServiceProvider.GetRequiredService<IAuditWriter>(),
            scope.ServiceProvider.GetRequiredService<IAgencyRolePermissions>(),
            scope.ServiceProvider.GetRequiredService<ISeparationOfDuties>(),
            await GetCallerAccountAsync(scope),
            (Guid.TryParse(caller.FindFirst("jurisdiction")?.Value, out var jurisdiction) ? jurisdiction : null,
                Guid.TryParse(caller.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var callerId) ? callerId : null),
            // The caller's own origin (the circuit's or the request's), not one from the new scope, which knows neither and
            // would record a person's grant over the web as System, with no address or session (CJIS AU-3).
            auditOrigin,
            targetUserId,
            grants,
            kind,
            RoleDays.ForGood(Organization(scope)),
            logger);
        return refusal switch
        {
            null => null,
            SeparationOfDutiesRefusedException enforced => IdentityResult.Failed(new IdentityError
            {
                Code = UserRoleAssignmentRule.SeparationOfDutiesCode, Description = enforced.Message,
            }),
            _ => IdentityResult.Failed(new IdentityError { Code = UserRoleAssignmentRule.AuditUnavailableCode, Description = refusal.Message }),
        };
    }

    public async Task<IdentityResult> GetNewAccountRefusalAsync(string firstName, string lastName, string email)
    {
        await using var accounts = AccountsContextLease.Create(serviceScopeFactory);
        var user = new ApplicationUser { UserName = email, Email = email, FirstName = firstName, LastName = lastName };

        // The validators Identity's own create runs before it saves; none of them saves anything.
        var refusals = new List<IdentityError>();
        foreach (var validator in accounts.Users.UserValidators)
            refusals.AddRange((await validator.ValidateAsync(accounts.Users, user)).Errors);
        return refusals.Count == 0 ? IdentityResult.Success : IdentityResult.Failed([.. refusals]);
    }

    public async Task<UserCreation> CreateAsync(
        string firstName, string lastName, string email,
        Guid jurisdictionId, Guid primaryAgencyId,
        IEnumerable<string> roles, IEnumerable<Guid> agencyIds)
    {
        string? temporary = null;
        var (result, userId) = await CreateAsync(firstName, lastName, email, password: null, jurisdictionId, primaryAgencyId,
            roles, agencyIds, generated => temporary = generated);
        // The password goes back only with the account it opens.
        return new UserCreation(result, userId, result.Succeeded && userId is not null ? temporary : null);
    }

    public Task<(IdentityResult Result, string? UserId)> CreateAsync(
        string firstName, string lastName, string email, string password,
        Guid jurisdictionId, Guid primaryAgencyId,
        IEnumerable<string> roles, IEnumerable<Guid> agencyIds) =>
        CreateAsync(firstName, lastName, email, (string?)password, jurisdictionId, primaryAgencyId, roles, agencyIds, generated: null);

    /// <summary>
    /// Creates the account with <paramref name="password"/>, or with a generated one handed to <paramref name="generated"/>
    /// when it is null. Either way the password is temporary (roadmap 1.5, D14).
    /// </summary>
    private async Task<(IdentityResult Result, string? UserId)> CreateAsync(
        string firstName, string lastName, string email, string? password,
        Guid jurisdictionId, Guid primaryAgencyId,
        IEnumerable<string> roles, IEnumerable<Guid> agencyIds, Action<string>? generated)
    {
        await using var accounts = AccountsContextLease.Create(serviceScopeFactory);
        var callerAgencies = await GetCallerReachAsync(accounts);
        if (callerAgencies is not null &&
            (!callerAgencies.Contains(primaryAgencyId) || agencyIds.Any(a => !callerAgencies.Contains(a))))
            return (Refused(), null);

        // Roles are given through the role writer of 1.3 PR 7b (UserRoleAssignment: D27, D37, the warning row), which the
        // create request calls once the account exists; here only a Super user gives one (the Super pages' jurisdiction
        // admins, no D37 limit).
        var roleList = roles.ToList();
        var agencyList = agencyIds.ToList();
        if (callerAgencies is not null && roleList.Count > 0)
            return (RolesThroughRequest(), null);
        if (UnknownRoleRefusal(roleList) is { } unknownRole)
            return (unknownRole, null);

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = firstName,
            LastName = lastName,
            IsActive = true,
            JurisdictionId = jurisdictionId,
            AgencyId = primaryAgencyId,
        };

        // Roadmap 1.5 (D14; CJIS IA-5 e): the password works once, to set the user's own, within 7 days.
        TemporaryPasswords.Mark(user, Now(accounts));
        if (password is null)
        {
            password = await TemporaryPasswords.GenerateAsync(accounts.Users, accounts.Services.GetRequiredService<IAccountRules>(), user);
            generated?.Invoke(password);
        }

        var result = await accounts.Users.CreateAsync(user, password);
        if (!result.Succeeded) return (result, null);

        if (roleList.Count > 0)
            await accounts.Users.AddToRolesAsync(user, roleList);

        if (agencyList.Count > 0)
        {
            accounts.Context.UserAgencies.AddRange(
                agencyList.Select(aId => ApplicationUserAgency.Create(user.Id, aId)));
            await accounts.Context.SaveChangesAsync();
        }

        return (result, user.Id);
    }

    public async Task<IdentityResult> UpdateAsync(
        string userId, string firstName, string lastName, string email, bool isActive,
        Guid primaryAgencyId, IEnumerable<string> roles, IEnumerable<Guid> agencyIds)
    {
        await using var accounts = AccountsContextLease.Create(serviceScopeFactory);
        var user = await accounts.Users.FindByIdAsync(userId);
        if (user is null)
            return IdentityResult.Failed(new IdentityError { Description = "User not found." });
        if (await SuperOnlyRefusalAsync(accounts, user) is { } superOnly)
            return superOnly;

        // Nobody changes their own roles (roadmap 1.3, D27), Super included; editing the rest of one's own account is
        // allowed. Checked before anything is written.
        var currentRoles = await accounts.Users.GetRolesAsync(user);
        var desiredRoles = roles.ToList();
        var toAdd = desiredRoles.Except(currentRoles).ToList();
        var toRemove = currentRoles.Except(desiredRoles).ToList();
        if ((toAdd.Count > 0 || toRemove.Count > 0) && userId == await GetCallerIdAsync())
            return IdentityResult.Failed(new IdentityError
            {
                Code = UserRoleAssignmentRule.OwnRolesCode,
                Description = UserRoleAssignmentRule.OwnRoles,
            });
        if (UnknownRoleRefusal(toAdd) is { } unknownRole)
            return unknownRole;

        // An agency administrator's role changes go through the role writer of 1.3 PR 7b (UserRoleAssignment), which the
        // update request calls after this save; here only a Super user changes roles (the Super pages' jurisdiction admins).
        if ((toAdd.Count > 0 || toRemove.Count > 0) && await GetCallerAgencyIdsAsync(accounts) is not null)
            return RolesThroughRequest();

        // Nor a Super user's change of a demo account's roles while the demo runs (the owner's ruling of 13 December, about
        // 14:29, #705), as the role writer refuses an agency administrator's: the shared account's roles are what every visitor
        // signs in with.
        if ((toAdd.Count > 0 || toRemove.Count > 0) && configuration.GetValue("Demo:Enabled", true)
            && await IsDemoAccountAsync(accounts, user))
            return IdentityResult.Failed(new IdentityError
            {
                Code = Modules.Records.Application.Users.UserAccountRefusals.DemoAccountCode,
                Description = Modules.Records.Application.Users.UserAccountRefusals.DemoAccountRolesNotChanged,
            });

        // A Super user's save (the Super pages, which list every user holding Admin) keeps each agency's last administrator too
        // (LastAdministratorRule), whether it takes a role or an agency away or deactivates the account, in turn with the requests'
        // own saves. An agency administrator's request asks the rule and holds the turn: their role changes are refused above.
        var requestedAgencies = agencyIds.ToList();
        var (turn, busy) = await EnterAsSuperAsync(accounts, userId, requestedAgencies.Append(primaryAgencyId));
        await using var serialized = turn;
        if (busy is not null)
            return busy;
        if (serialized is not null && await LastAdministratorRefusalAsync(userId, account => account with
            {
                Roles = desiredRoles,
                IsActive = isActive,
                HomeAgencyId = primaryAgencyId,
                Agencies = requestedAgencies.Append(primaryAgencyId).Where(a => a != Guid.Empty).Distinct().ToList(),
            }) is { } lastAdministrator)
            return lastAdministrator;

        // Changing the email a password reset goes to lets the caller take the account over (D37).
        if (!string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase)
            && await AccountTakeoverRefusalAsync(accounts, user) is { } takeover)
            return takeover;

        var callerAgencies = await GetCallerReachAsync(accounts);
        List<(string Role, Guid AgencyId)> grantList = [];
        if (callerAgencies is not null)
        {
            var targetAgencies = await AgencyMembership.GetAgencyIdsAsync(accounts.Context, userId);
            if (!targetAgencies.Overlaps(callerAgencies))
                return Refused();

            // Only agencies the caller belongs to can be granted or removed. Assignments to
            // other agencies are kept as they are, and so is a primary agency outside them.
            if (requestedAgencies.Any(a => !callerAgencies.Contains(a)))
                return Refused();

            var existingAssignments = await accounts.Context.UserAgencies
                .Where(ua => ua.UserId == userId)
                .Select(ua => ua.AgencyId)
                .ToListAsync();
            requestedAgencies = requestedAgencies
                .Concat(existingAssignments.Where(a => !callerAgencies.Contains(a)))
                .Distinct()
                .ToList();

            if (!callerAgencies.Contains(user.AgencyId))
                primaryAgencyId = user.AgencyId;
            else if (!callerAgencies.Contains(primaryAgencyId))
                return Refused();

            // Nobody gives what they do not hold (D37): an agency added gives the user's roles there (roles themselves change
            // only through the role writer, refused above). Taking one away is held to what the caller holds there by the request
            // (UpdateUserAccountCommand; the owner's ruling of 13 December, Q1, #706).
            var finalAgencies = requestedAgencies.Append(primaryAgencyId).Where(a => a != Guid.Empty).ToHashSet();
            grantList = currentRoles
                .SelectMany(role => finalAgencies.Where(a => !targetAgencies.Contains(a)).Select(agency => (role, agency)))
                .ToList();
            if (await RoleGrantRefusalAsync(callerAgencies, grantList) is { } refusal)
                return refusal;
        }

        // Nor a demo account's agencies or home agency while the demo runs (the owner's ruling of 13 December, about 16:09,
        // Q4), whoever asks: its agencies are where its visitors work. Checked before anything is written.
        var memberships = await accounts.Context.UserAgencies.Where(ua => ua.UserId == userId).Select(ua => ua.AgencyId).ToListAsync();
        if ((user.AgencyId != primaryAgencyId || !memberships.ToHashSet().SetEquals(requestedAgencies))
            && configuration.GetValue("Demo:Enabled", true) && await IsDemoAccountAsync(accounts, user))
            return IdentityResult.Failed(new IdentityError
            {
                Code = Modules.Records.Application.Users.UserAccountRefusals.DemoAccountCode,
                Description = Modules.Records.Application.Users.UserAccountRefusals.DemoAccountAgenciesNotChanged,
            });

        // Restricted access given under D27's Warn mode is recorded before anything is saved (fail closed).
        if (await AuditRestrictedAccessGivenAsync(userId, grantList) is { } unaudited)
            return unaudited;

        user.FirstName = firstName;
        user.LastName = lastName;
        user.Email = email;
        user.UserName = email;
        user.NormalizedEmail = email.ToUpperInvariant();
        user.NormalizedUserName = email.ToUpperInvariant();
        var deactivating = user.IsActive && !isActive;
        user.IsActive = isActive;
        var primaryChanged = user.AgencyId != primaryAgencyId;
        var agenciesBefore = memberships.Append(user.AgencyId).ToHashSet();
        user.AgencyId = primaryAgencyId;

        var existing = await accounts.Context.UserAgencies.Where(ua => ua.UserId == userId).ToListAsync();
        var agenciesChanged = primaryChanged
            || !existing.Select(ua => ua.AgencyId).ToHashSet().SetEquals(requestedAgencies);
        var accessChanged = toAdd.Count > 0 || toRemove.Count > 0 || agenciesChanged;

        // Deactivation, and any change of roles or agencies, rotates the security stamp (saving the other changes in the
        // same write), so the user's existing sign-ins fail validation on their next check and carry no old roles (D37).
        var result = deactivating || accessChanged
            ? await accounts.Users.UpdateSecurityStampAsync(user)
            : await accounts.Users.UpdateAsync(user);
        if (!result.Succeeded) return result;

        // Removals first, then the agencies, then the roles added, so a failure part-way never leaves a role in an agency
        // the check did not cover.
        if (toRemove.Count > 0) await accounts.Users.RemoveFromRolesAsync(user, toRemove);

        accounts.Context.UserAgencies.RemoveRange(existing);
        var desiredAgencies = requestedAgencies;
        if (desiredAgencies.Count > 0)
            accounts.Context.UserAgencies.AddRange(desiredAgencies.Select(aId => ApplicationUserAgency.Create(userId, aId)));

        // Whoever leaves an agency holds nothing assigned to them there (1.3R, R29), in the same save. In an agency they join too:
        // nothing is open there, but should a row be, joining must not give back a role nobody checked now. Nor is what an agency
        // said of them kept for their return (PR 5c).
        var agenciesNow = desiredAgencies.Append(primaryAgencyId).ToHashSet();
        await WithdrawFromAgenciesAsync(accounts, userId, agenciesBefore.Where(a => !agenciesNow.Contains(a))
            .Concat(agenciesNow.Where(a => !agenciesBefore.Contains(a))).ToList());
        await accounts.Context.SaveChangesAsync();

        if (toAdd.Count > 0)
        {
            var added = await accounts.Users.AddToRolesAsync(user, toAdd);
            if (!added.Succeeded) return added;
        }

        return result;
    }

    public async Task<PasswordReset> ResetPasswordAsync(string userId)
    {
        await using var accounts = AccountsContextLease.Create(serviceScopeFactory);
        var user = await accounts.Users.FindByIdAsync(userId);
        if (user is null)
            return new PasswordReset(IdentityResult.Failed(new IdentityError { Description = "User not found." }), null);
        // An administrator changes their own password on their password page, with their current one; a reset here would
        // skip that check (roadmap 1.5, D15; the owner's ruling of 13 December, classic B1a).
        if (user.Id == await GetCallerIdAsync())
            return new PasswordReset(IdentityResult.Failed(new IdentityError
            {
                Code = Modules.Records.Application.Users.UserAccountRefusals.OwnPasswordCode,
                Description = Modules.Records.Application.Users.OwnPasswordResetRefusedException.Text,
            }), null);
        if (await SuperOnlyRefusalAsync(accounts, user) is { } superOnly)
            return new PasswordReset(superOnly, null);

        if (!await CanManageUserAsync(accounts, userId))
            return new PasswordReset(Refused(), null);

        // While the demo runs, a demo account's password is public (or it has none) and is never changed: a new one would
        // sign every demo visitor out (issue #91), and the account could never clear the temporary password's reason, since
        // its own change is refused too (D16).
        if (configuration.GetValue("Demo:Enabled", true) && await IsDemoAccountAsync(accounts, user))
            return new PasswordReset(IdentityResult.Failed(new IdentityError
            {
                Code = "DemoAccount",
                Description = "A demo account's password can't be reset while the demo is on.",
            }), null);

        if (await AccountTakeoverRefusalAsync(accounts, user) is { } takeover)
            return new PasswordReset(takeover, null);

        // Roadmap 1.5 (D14; CJIS IA-5 e): the application chooses the password, shows it once, and it works for 7 days, to set
        // the user's own. Marked in the save that sets it, so the account's rows say both at once.
        var (reason, expires) = (user.PasswordChangeRequired, user.TemporaryPasswordExpiresUtc);
        var password = await TemporaryPasswords.GenerateAsync(accounts.Users, accounts.Services.GetRequiredService<IAccountRules>(), user);
        TemporaryPasswords.Mark(user, Now(accounts));
        var token = await accounts.Users.GeneratePasswordResetTokenAsync(user);
        var result = await accounts.Users.ResetPasswordAsync(user, token, password);
        if (!result.Succeeded)
        {
            (user.PasswordChangeRequired, user.TemporaryPasswordExpiresUtc) = (reason, expires);
            return new PasswordReset(result, null);
        }
        return new PasswordReset(result, password);
    }

    public async Task<IdentityResult> UnlockAsync(string userId)
    {
        await using var accounts = AccountsContextLease.Create(serviceScopeFactory);
        var user = await accounts.Users.FindByIdAsync(userId);
        if (user is null)
            return IdentityResult.Failed(new IdentityError { Description = "User not found." });
        if (await SuperOnlyRefusalAsync(accounts, user) is { } superOnly)
            return superOnly;

        if (!await CanManageUserAsync(accounts, userId))
            return Refused();

        var result = await accounts.Users.SetLockoutEndDateAsync(user, null);
        if (!result.Succeeded) return result;

        result = await accounts.Users.ResetAccessFailedCountAsync(user);
        if (result.Succeeded)
            logger.LogWarning("User {UserId} unlocked by {AdminId}.", userId, await GetCallerIdAsync());
        return result;
    }

    public async Task<IdentityResult> ResetMfaAsync(string userId)
    {
        await using var accounts = AccountsContextLease.Create(serviceScopeFactory);
        var user = await accounts.Users.FindByIdAsync(userId);
        if (user is null)
            return IdentityResult.Failed(new IdentityError { Description = "User not found." });
        // An administrator resets their own authenticator app on their two-step sign-in page, which asks for their second
        // factor; a reset here would skip that check (CJIS IA-5 n; the owner's ruling of 13 December, classic B1b).
        if (user.Id == await GetCallerIdAsync())
            return IdentityResult.Failed(new IdentityError
            {
                Code = Modules.Records.Application.Users.UserAccountRefusals.OwnAuthenticatorCode,
                Description = Modules.Records.Application.Users.OwnAuthenticatorResetRefusedException.Text,
            });
        if (await SuperOnlyRefusalAsync(accounts, user) is { } superOnly)
            return superOnly;

        if (!await CanManageUserAsync(accounts, userId))
            return Refused();
        if (await AccountTakeoverRefusalAsync(accounts, user) is { } takeover)
            return takeover;

        // Both calls rotate the security stamp, so the user's open sessions end within a minute.
        // A new key voids the old app entry; recovery codes are replaced when the user re-enrolls
        // and cannot be redeemed meanwhile, because recovery sign-in needs two-factor enabled.
        // Roadmap 1.5 (D14; CJIS IA-5(1)(a)(2)): a new password with the new enrolment, marked in the first save. A temporary
        // password not yet replaced stays the reason: it is the stricter one (it expires).
        user.PasswordChangeRequired ??= PasswordChangeReasons.Recovery;
        var result = await accounts.Users.SetTwoFactorEnabledAsync(user, false);
        if (!result.Succeeded) return result;

        result = await accounts.Users.ResetAuthenticatorKeyAsync(user);
        if (result.Succeeded)
            logger.LogWarning("Authenticator app for user {UserId} reset by {AdminId}.", userId, await GetCallerIdAsync());
        return result;
    }

    private static DateTime Now(AccountsContextLease accounts) =>
        (accounts.Services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    private async Task<string?> GetCallerIdAsync()
        => (await callerResolver.GetAsync()).FindFirst(ClaimTypes.NameIdentifier)?.Value;

    public async Task<IdentityResult> DeleteAsync(string userId)
    {
        await using var accounts = AccountsContextLease.Create(serviceScopeFactory);
        var user = await accounts.Users.FindByIdAsync(userId);
        if (user is null)
            return IdentityResult.Failed(new IdentityError { Description = "User not found." });
        if (await SuperOnlyRefusalAsync(accounts, user) is { } superOnly)
            return superOnly;

        if (!await CanManageUserAsync(accounts, userId))
            return Refused();

        // Nor does a Super user delete an agency's last administrator; an agency administrator's request has asked.
        var (turn, busy) = await EnterAsSuperAsync(accounts, userId, []);
        await using var serialized = turn;
        if (busy is not null)
            return busy;
        if (serialized is not null && await LastAdministratorRefusalAsync(userId, _ => null) is { } lastAdministrator)
            return lastAdministrator;

        var agencies = await accounts.Context.UserAgencies.Where(ua => ua.UserId == userId).ToListAsync();
        accounts.Context.UserAgencies.RemoveRange(agencies);
        // What was assigned to them ends with the account (1.3R, R29); the rows stay, for who held a role when. The marker goes.
        await WithdrawFromAgenciesAsync(accounts, userId, agencies: null);
        await accounts.Context.SaveChangesAsync();

        return await accounts.Users.DeleteAsync(user);
    }

    public async Task<UserDto?> GetManageableByIdAsync(string userId)
    {
        await using (var accounts = AccountsContextLease.Create(serviceScopeFactory))
        {
            var user = await accounts.Users.FindByIdAsync(userId);
            if (user is null
                || await SuperOnlyRefusalAsync(accounts, user) is not null
                || !await CanManageUserAsync(accounts, userId))
                return null;
        }

        return await GetByIdAsync(userId);
    }

    private async Task<bool> CanManageUserAsync(AccountsContextLease accounts, string userId)
    {
        var callerAgencies = await GetCallerReachAsync(accounts);
        if (callerAgencies is null)
            return true;

        var targetAgencies = await AgencyMembership.GetAgencyIdsAsync(accounts.Context, userId);
        return targetAgencies.Overlaps(callerAgencies);
    }

    public async Task<List<string>> GetAvailableRolesAsync()
    {
        var excluded = new[] { RoleNames.Super };
        using var scope = serviceScopeFactory.CreateScope();
        var readDb = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        return await readDb.Roles
            .Where(r => !excluded.Contains(r.Name))
            .Select(r => r.Name!)
            .OrderBy(r => r)
            .ToListAsync();
    }

    public async Task<List<Agency>> GetAgenciesForUserAsync(string userId)
    {
        using var scope = serviceScopeFactory.CreateScope();
        var readDb = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        var user = await readDb.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == userId);

        if (user is null)
            return [];

        var agencyIds = await readDb.UserAgencies
            .Where(ua => ua.UserId == userId)
            .Select(ua => ua.AgencyId)
            .ToListAsync();

        if (user.AgencyId != Guid.Empty && !agencyIds.Contains(user.AgencyId))
            agencyIds.Add(user.AgencyId);

        return await readDb.Agencies
            .Where(a => a.JurisdictionId == user.JurisdictionId && agencyIds.Contains(a.Id))
            .OrderBy(a => a.Name)
            .ToListAsync();
    }

    private static UserDto ToDto(ApplicationUser u, List<string> roles, List<Guid> agencyIds)
        => new(u.Id, u.Email ?? string.Empty, u.FirstName, u.LastName, u.FullName,
               u.IsActive, u.JurisdictionId, u.AgencyId, roles, agencyIds,
               IsLockedOut: u.LockoutEnd is { } end && end > DateTimeOffset.UtcNow,
               MfaEnabled: u.TwoFactorEnabled);

    private static async Task<List<UserDto>> BuildUserDtosAsync(AuthDbContext readDb, List<ApplicationUser> users)
    {
        if (users.Count == 0) return [];

        var userIds = users.Select(u => u.Id).ToList();

        var roleNames = await readDb.Roles.ToDictionaryAsync(r => r.Id, r => r.Name ?? string.Empty);
        var userRoleEntries = await readDb.UserRoles
            .Where(ur => userIds.Contains(ur.UserId))
            .ToListAsync();
        var rolesByUserId = userRoleEntries
            .GroupBy(ur => ur.UserId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(ur => roleNames.GetValueOrDefault(ur.RoleId, string.Empty))
                      .Where(n => n.Length > 0)
                      .ToList());

        var agencyAssignments = await readDb.UserAgencies
            .Where(ua => userIds.Contains(ua.UserId))
            .ToListAsync();
        var agenciesByUserId = agencyAssignments
            .GroupBy(ua => ua.UserId)
            .ToDictionary(g => g.Key, g => g.Select(ua => ua.AgencyId).ToList());

        return users.Select(u => ToDto(
            u,
            rolesByUserId.GetValueOrDefault(u.Id, []),
            agenciesByUserId.GetValueOrDefault(u.Id, []))).ToList();
    }
}
