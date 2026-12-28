using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Facts;

namespace Modules.Records.Application.Reports.Public;

/// <summary>
/// Who may prepare and issue an output that leaves the agency (roadmap 1.21, D27, D37, D40, the owner's ruling on question 2).
/// <c>reports.public</c> is on every request (its attribute); the handlers then require, here:
/// <list type="bullet">
/// <item><c>restricted.juvenile</c> and <c>restricted.sensitive</c> at agency scope, since preparing reads juvenile and
/// sensitive records to leave them out, and issuing builds the output again (roadmap 1.3, PR 5, second part: held for some
/// units only, they would leave out of the reads the restricted records of the others);</item>
/// <item>at agency scope, the read permission of each record type the particular output reads, with its module on: a
/// switched-off module's rows are absent from the blotter, and a table that reads one is refused, as D11 says;</item>
/// <item>to prepare, one of the agency's preparer roles (<c>PublicOutputPreparerRoles</c>, Command by default); issuing needs
/// none, so someone who did not prepare can read and issue it.</item>
/// </list>
/// These checks sit in the handlers until 1.3 D34's <c>Requires</c> is built.
/// </summary>
internal static class PublicOutputAccess
{
    /// <summary>
    /// Refuses unless the user holds both restricted permissions and each read of <paramref name="reads"/> whose module is on;
    /// returns the reads whose module is on. A read whose module is off is not required: what it reads is absent.
    /// </summary>
    public static IReadOnlySet<string> RequireReads(
        ICurrentUserContext user, IAgencyModules modules, Guid agencyId, IEnumerable<string> reads)
    {
        foreach (var restricted in Restricted)
        {
            if (!HoldsAgencyWide(user, restricted))
                throw new ReportNeedsPermissionException(restricted, agencyWide: user.HasPermission(restricted));
        }
        var on = new HashSet<string>(StringComparer.Ordinal);
        foreach (var read in reads.Distinct(StringComparer.Ordinal))
        {
            if (!modules.Allows(agencyId, read))
                continue;
            if (!HoldsAgencyWide(user, read))
                throw new ReportNeedsPermissionException(read, agencyWide: user.HasPermission(read));
            on.Add(read);
        }
        return on;
    }

    /// <summary>The restricted-access permissions preparing and issuing need, each at agency scope.</summary>
    public static readonly IReadOnlyList<string> Restricted = [Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive];

    /// <summary>
    /// True when the user holds <paramref name="read"/> at agency scope (roadmap 1.3, PR 5): an output that leaves the agency is
    /// prepared, issued and handed out only by someone who reads all of what it covers, so two preparers get the same figures
    /// (D37). A read held narrower is refused as one not held.
    /// </summary>
    public static bool HoldsAgencyWide(ICurrentUserContext user, string read)
        => user.HasPermission(read) && user.ScopeOf(read) == PermissionScope.Agency;

    /// <summary>
    /// Refuses a preparer who is in none of the agency's preparer roles (question 2) that the agency has not retired: a retired
    /// role confers nothing, whatever the setting names (roadmap 1.3R, R5, <see cref="Roles.AgencyRoleNames.NotRetiredAsync"/>).
    /// </summary>
    public static async Task RequirePreparerRoleAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid agencyId, ReportSettings settings, CancellationToken cancellationToken)
    {
        var roles = await Roles.AgencyRoleNames.NotRetiredAsync(db, agencyId, settings.PreparerRoles, cancellationToken);
        if (roles.Any(user.IsInRole))
            return;
        // By what the agency calls them: the setting holds keys, and the key of a role the agency made says nothing (1.3R, R16).
        var rows = await db.AgencyRoles.AsNoTracking().Where(r => r.AgencyId == agencyId && roles.Contains(r.RoleName)).ToListAsync(cancellationToken);
        var names = roles.Select(k => Roles.NamedRoles.InAList(Roles.AgencyRoleNames.NameShown(k, rows.FirstOrDefault(r => r.RoleName == k))));
        throw new UnauthorizedAccessException(roles.Count == 0
            ? "Your agency does not prepare media blotters or public statistics (its setting names no role that may, or only retired ones)."
            : $"Only {string.Join(", ", names)} may prepare a media blotter or public statistics in your agency. " +
              "Someone in that role prepares it; you may read and issue it.");
    }

    /// <summary>
    /// Refuses while the agency's figures are not all built (D34): a public output is never prepared or issued while records
    /// are queued, so what leaves the agency is never built from rows a refresh is about to replace. Nor while the areas it would print are being
    /// worked out again (1.12, D24).
    /// </summary>
    public static async Task RequireReadyAsync(IApplicationDbContext db, Guid agencyId, ReportSettings settings, CancellationToken cancellationToken)
    {
        var areas = await PublicAreas.ReadAsync(db, settings, cancellationToken);
        if (!await areas.AreSettledAsync(db, cancellationToken)
            || await ReportFactsReadiness.ReadAsync(db, agencyId, cancellationToken) != ReportFactsStatus.Ready)
            throw new ReportFactsBuildingException();
    }
}
