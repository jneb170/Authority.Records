using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>An agency a session may work in: one the account belongs to, active, and in the account's jurisdiction.</summary>
public sealed record SessionAgency(Guid Id, Guid JurisdictionId, string Name, string Code);

/// <summary>
/// The agency a signed-in request works in (classic B0, D4): one answer, from the server's own record of the session and
/// the account's agencies now. Nothing the client sends takes part.
/// </summary>
public static class ActiveAgency
{
    /// <summary>
    /// The request's agency: the session's stored choice if the account may still work there; otherwise the home agency if
    /// it may; otherwise the first agency it may work in by name; otherwise <see cref="Guid.Empty"/>, which owns no record.
    /// </summary>
    /// <param name="stored">The session's stored choice (<see cref="UserSession.ActiveAgencyId"/>); null when none.</param>
    /// <param name="homeAgencyId">The account's own agency; <see cref="Guid.Empty"/> for a jurisdiction administrator.</param>
    /// <param name="usable">The agencies the account may work in now, in <see cref="AccountAgencies"/>' order.</param>
    public static Guid Resolve(Guid? stored, Guid homeAgencyId, IReadOnlyList<SessionAgency> usable)
    {
        if (stored is { } chosen && chosen != Guid.Empty && usable.Any(a => a.Id == chosen))
            return chosen;
        if (homeAgencyId != Guid.Empty && usable.Any(a => a.Id == homeAgencyId))
            return homeAgencyId;
        return usable.Count > 0 ? usable[0].Id : Guid.Empty;
    }

    /// <inheritdoc cref="Resolve(Guid?, Guid, IReadOnlyList{SessionAgency})"/>
    public static Guid Resolve(SessionState session) =>
        Resolve(session.ActiveAgencyId, session.HomeAgencyId, session.UsableAgencies);
}

/// <summary>
/// What a signed-in user may do in the agency their session works in (classic B0, D10): the active agency's version of
/// the roles they hold there (<see cref="IUserAgencyRoles"/>, roadmap 1.3R, R12), and a jurisdiction-level permission by the
/// roles and home agency their sign-in carries (<see cref="RolePermissions.IsGrantedInJurisdiction"/>), the one power that is
/// still asked of the claims. A session of an account that has
/// a home agency but may work in none now (its agencies deactivated or left, before the stamp check ends the session)
/// works in no agency, and holds no agency-level permission there: <see cref="Guid.Empty"/> has no stored roles, so the
/// default role set would otherwise answer for it, with nothing the agency took away. A jurisdiction administrator (no
/// home agency) and a Super user keep what they held at <see cref="Guid.Empty"/> before B0.
/// </summary>
public static class ActiveAgencyPermissions
{
    /// <summary>Whether <paramref name="user"/>, signed in, holds <paramref name="permission"/> working in <paramref name="activeAgencyId"/>.</summary>
    public static bool IsGranted(
        IAgencyRolePermissions roles, IUserAgencyRoles userRoles, ClaimsPrincipal user, Guid activeAgencyId, string permission) =>
        MayHold(activeAgencyId, HomeAgencyOf(user), permission)
        && roles.IsGrantedToUser(
            activeAgencyId, HomeAgencyOf(user), UserIdOf(user), permission, IsInRole(userRoles, user, activeAgencyId, permission));

    /// <summary>The scope at which the user holds <paramref name="permission"/> there, as <see cref="IsGranted"/> decides.</summary>
    public static PermissionScope? ScopeOf(
        IAgencyRolePermissions roles, IUserAgencyRoles userRoles, ClaimsPrincipal user, Guid activeAgencyId, string permission) =>
        MayHold(activeAgencyId, HomeAgencyOf(user), permission)
            ? roles.ScopeOfForUser(
                activeAgencyId, HomeAgencyOf(user), UserIdOf(user), permission, IsInRole(userRoles, user, activeAgencyId, permission))
            : null;

    /// <summary>The roles <paramref name="user"/> holds in the agency they work in; none when they are not signed in.</summary>
    public static IReadOnlyList<string> RolesOf(IUserAgencyRoles userRoles, ClaimsPrincipal? user, Guid activeAgencyId) =>
        user?.Identity?.IsAuthenticated == true ? userRoles.RolesOf(activeAgencyId, UserIdOf(user)) : [];

    /// <summary>As <see cref="RolesOf"/>, the roles they hold on every day from today on (<see cref="IUserAgencyRoles.RolesForGood"/>).</summary>
    public static IReadOnlyList<string> RolesForGood(IUserAgencyRoles userRoles, ClaimsPrincipal? user, Guid activeAgencyId) =>
        user?.Identity?.IsAuthenticated == true ? userRoles.RolesForGood(activeAgencyId, UserIdOf(user)) : [];

    /// <summary>As <see cref="RolesOf"/>, the roles they hold today or later (<see cref="IUserAgencyRoles.RolesNowOrLater"/>).</summary>
    public static IReadOnlyList<string> RolesNowOrLater(IUserAgencyRoles userRoles, ClaimsPrincipal? user, Guid activeAgencyId) =>
        user?.Identity?.IsAuthenticated == true ? userRoles.RolesNowOrLater(activeAgencyId, UserIdOf(user)) : [];

    /// <summary>
    /// As <see cref="ScopeOf"/>, by the roles they hold for good. A jurisdiction-level permission has no dates: it stays with the
    /// sign-in's own roles.
    /// </summary>
    public static PermissionScope? ScopeForGood(
        IAgencyRolePermissions roles, IUserAgencyRoles userRoles, ClaimsPrincipal user, Guid activeAgencyId, string permission) =>
        MayHold(activeAgencyId, HomeAgencyOf(user), permission)
            ? roles.ScopeOfForUser(
                activeAgencyId, HomeAgencyOf(user), UserIdOf(user), permission,
                Permissions.IsJurisdictionLevel(permission) ? user.IsInRole : RolesForGood(userRoles, user, activeAgencyId).Contains)
            : null;

    /// <summary>
    /// The user's own agency (their <c>agency</c> claim); <see cref="Guid.Empty"/> when they have none. It decides a
    /// jurisdiction-level permission, and whether a session in no agency may hold an agency-level one (D10).
    /// </summary>
    public static Guid HomeAgencyOf(ClaimsPrincipal user) => GuidOf(user.FindFirst("agency"));

    /// <summary>The signed-in user's id; <see cref="Guid.Empty"/>, who holds no role, for a principal that names none.</summary>
    private static Guid UserIdOf(ClaimsPrincipal user) => GuidOf(user.FindFirst(ClaimTypes.NameIdentifier));

    private static Guid GuidOf(Claim? claim) => Guid.TryParse(claim?.Value, out var id) ? id : Guid.Empty;

    // Whom to ask whether the user is in a role: the claims for a jurisdiction-level power, the roles they hold in the agency
    // for everything else.
    private static Func<string, bool> IsInRole(IUserAgencyRoles userRoles, ClaimsPrincipal user, Guid activeAgencyId, string permission) =>
        Permissions.IsJurisdictionLevel(permission) ? user.IsInRole : userRoles.RolesOf(activeAgencyId, UserIdOf(user)).Contains;

    /// <summary>
    /// Whether a session holds no agency-level permission at all: it works in no agency, and its account has a home agency.
    /// The classic layout shows such a session its banner in place of a page (D10).
    /// </summary>
    public static bool HoldsNoAgencyPermission(Guid activeAgencyId, Guid homeAgencyId) =>
        activeAgencyId == Guid.Empty && homeAgencyId != Guid.Empty;

    private static bool MayHold(Guid activeAgencyId, Guid homeAgencyId, string permission) =>
        !HoldsNoAgencyPermission(activeAgencyId, homeAgencyId) || Permissions.IsJurisdictionLevel(permission);
}

/// <summary>
/// The answer of <see cref="ActiveAgency.Resolve(SessionState)"/>, put on every signed-in request of an account that may
/// belong to an agency (not Super) by <c>SessionStateMiddleware</c>, and read by <see cref="HttpTenantProvider"/>,
/// <see cref="HttpCurrentUserContext"/>, the API's <c>X-Active-Agency</c> check and <c>GET /api/v1/auth/me</c>.
/// </summary>
/// <param name="AgencyId">The agency the request works in; <see cref="Guid.Empty"/> when the account may work in none.</param>
/// <param name="Agencies">The agencies the session may switch to, the active one included.</param>
public sealed record ActiveAgencyFeature(Guid AgencyId, IReadOnlyList<SessionAgency> Agencies);

/// <summary>
/// An agency whose settings limit a session, and the region whose values it may be using (roadmap 3.11, D8): an agency that
/// stores nothing has no row to tell its region by, so it is named here.
/// </summary>
/// <param name="AgencyId"><see cref="Guid.Empty"/> for an account of the region that belongs to no agency.</param>
public readonly record struct AgencyInRegion(Guid JurisdictionId, Guid AgencyId);

/// <summary>An account's agencies now, as the session checks and the switch read them (classic B0, D4).</summary>
/// <param name="Home">The account's own agency (<see cref="ApplicationUser.AgencyId"/>); <see cref="Guid.Empty"/> when none.</param>
/// <param name="Jurisdiction">The account's jurisdiction.</param>
/// <param name="All">Every agency it belongs to, its own included, whatever their state, each with its own region (for 1.5 D8's strictest timer).</param>
/// <param name="Usable">
/// Those it may work in: active and in <paramref name="Jurisdiction"/>, by name (ordinal, ignoring case), then by code and
/// id, so the first is the same on every read.
/// </param>
public sealed record AccountAgencies(Guid Home, Guid Jurisdiction, IReadOnlyList<AgencyInRegion> All, IReadOnlyList<SessionAgency> Usable)
{
    /// <summary>An account the database no longer holds: no agency at all.</summary>
    public static readonly AccountAgencies None = new(Guid.Empty, Guid.Empty, [], []);

    /// <summary>The agencies of each of <paramref name="userIds"/>, read in three queries. An unknown id is left out.</summary>
    public static async Task<Dictionary<string, AccountAgencies>> LoadAsync(
        AuthDbContext db, IReadOnlyCollection<string> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct(StringComparer.Ordinal).ToList();
        var own = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.AgencyId, u.JurisdictionId }).ToListAsync(cancellationToken);
        var memberships = await db.UserAgencies.AsNoTracking().Where(m => ids.Contains(m.UserId))
            .Select(m => new { m.UserId, m.AgencyId }).ToListAsync(cancellationToken);
        var agenciesOf = own.Select(u => (UserId: u.Id, u.AgencyId))
            .Concat(memberships.Select(m => (m.UserId, m.AgencyId)))
            .Where(a => a.AgencyId != Guid.Empty)
            .ToLookup(a => a.UserId, a => a.AgencyId, StringComparer.Ordinal);

        var agencyIds = agenciesOf.SelectMany(g => g).Distinct().ToList();
        var agencies = await db.Agencies.AsNoTracking().Where(a => agencyIds.Contains(a.Id))
            .Select(a => new { a.Id, a.JurisdictionId, a.IsActive, a.Name, a.Code }).ToListAsync(cancellationToken);

        var regionOf = agencies.ToDictionary(a => a.Id, a => a.JurisdictionId);

        return own.ToDictionary(u => u.Id, u =>
        {
            var all = agenciesOf[u.Id].Distinct().ToList();
            var usable = agencies
                .Where(a => all.Contains(a.Id) && a.IsActive && a.JurisdictionId == u.JurisdictionId && u.JurisdictionId != Guid.Empty)
                .Select(a => new SessionAgency(a.Id, a.JurisdictionId, a.Name, a.Code))
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Name, StringComparer.Ordinal)
                .ThenBy(a => a.Code, StringComparer.Ordinal)
                .ThenBy(a => a.Id)
                .ToList();
            return new AccountAgencies(
                u.AgencyId, u.JurisdictionId, [.. all.Select(a => new AgencyInRegion(regionOf.GetValueOrDefault(a, u.JurisdictionId), a))], usable);
        }, StringComparer.Ordinal);
    }
}
