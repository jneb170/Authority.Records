using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Officers;

/// <summary>
/// Names an incident's officers of record (post-MVP item 1) in the save that changes the report: its creator as the
/// reporting officer when the report is created, and the officers a page save lists. Each newly named agency user is checked
/// here and kept with their name and badge as they are now:
/// <list type="bullet">
/// <item>an active user of the agency (one who works in it, as its user directory lists them), or the user saving;</item>
/// <item>a reporting officer holds <c>incident.write</c> in the agency, since being named lets them work on the report as its
/// writer does (the <see cref="Domain.Common.RecordAccessReason.OfficerOfRecord"/> grant);</item>
/// <item>and, on a restricted report, a reporting officer who could not see it already is refused: a grant is never a way to
/// come to see a record (D21), so naming someone does not open a restricted report to them. The refusal reads as the one for
/// a user who cannot write reports, so it does not say the report is restricted.</item>
/// <item>A save that also moves when the incident happened can make the report Juvenile (the restriction stamper decides it
/// after the write, from the people's ages on the new date), so there a reporting officer must also qualify for Juvenile,
/// or already have a grant on the report.</item>
/// </list>
/// Assisting officers are named only (no grant), so any active user of the agency may be one, or an officer of another agency
/// by hand. An officer kept from before is not checked again.
/// <para>Each method works in the handler's own database context (its <c>db</c> argument; contexts are transient), so what it
/// adds is saved with the handler's change. The hosts register every service it asks for. They are optional so a test host that never names another user (and
/// so registers no user directory) still creates reports; naming another user there fails loudly.</para>
/// </summary>
public sealed class IncidentOfficersWriter(
    ITenantProvider tenant,
    IUserDirectory? directory = null,
    IAgencyRolePermissions? roles = null,
    IUserRecordAccess? userAccess = null,
    IUserLookupService? users = null,
    TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Names the user creating <paramref name="incident"/> its reporting officer, in the save that creates it.</summary>
    public async Task NameCreatorAsync(IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var me = tenant.GetUserId();
        if (me == Guid.Empty)
            return;
        var identity = await SelfAsync(db, incident.AgencyId, me, cancellationToken);
        db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(incident, OfficerOfRecordRoles.Reporting, me, identity.Name, identity.BadgeNumber,
            position: 0, me, _time.GetUtcNow().UtcDateTime));
    }

    /// <summary>
    /// Makes <paramref name="incident"/>'s officers <paramref name="desired"/>, in its order, and notes the change on the
    /// incident (a new content version and an audit row). Nothing to do when they are already those.
    /// </summary>
    /// <param name="mayBecomeJuvenile">The same save moves when the incident happened.</param>
    public async Task SetAsync(IApplicationDbContext db, Incident incident, IReadOnlyList<OfficerChoice> desired, CancellationToken cancellationToken,
        bool mayBecomeJuvenile = false)
    {
        var me = tenant.GetUserId();
        // The list's own rules first, so a long or malformed list is refused before anyone is looked up.
        desired = IncidentOfficers.Validated(desired);
        var current = await db.OfficersOfRecord
            .Where(o => o.OwnerType == Domain.Common.RestrictableRecordTypes.Incident && o.OwnerId == incident.Id)
            .ToListAsync(cancellationToken);

        var keptUsers = current.Where(o => o.UserId is not null).Select(o => (o.Role, o.UserId!.Value)).ToHashSet();
        var newlyNamed = desired
            .Where(c => c.UserId is { } id && id != Guid.Empty)
            .Select(c => (c.Role, UserId: c.UserId!.Value))
            .Where(c => !keptUsers.Contains(c))
            .ToList();

        var identities = new Dictionary<Guid, OfficerIdentity>();
        if (newlyNamed.Count > 0)
        {
            var agencyId = incident.AgencyId;
            var namesOthers = newlyNamed.Any(n => n.UserId != me);
            if (namesOthers && (directory is null || roles is null || userAccess is null))
                throw new InvalidOperationException("Naming another user an officer of record needs the user directory, roles and record access.");
            // The agency's users of its own jurisdiction, as the access reads list them (AgencyUsers): a member from another
            // jurisdiction, or with none, cannot work in the agency.
            var agencyUsers = namesOthers
                ? (await directory!.GetAgencyUsersAsync(agencyId, cancellationToken))
                    .Where(u => u.JurisdictionId == incident.JurisdictionId).ToDictionary(u => u.UserId)
                : [];
            var badges = await BadgesAsync(db, agencyId, newlyNamed.Select(n => n.UserId), cancellationToken);
            foreach (var (role, userId) in newlyNamed.DistinctBy(n => n.UserId))
            {
                if (userId == me)
                {
                    identities[userId] = await SelfAsync(db, agencyId, me, cancellationToken);
                    continue;
                }
                if (!agencyUsers.TryGetValue(userId, out var user) || !user.IsActive)
                    throw new DomainException("officers.user.unknown", "Officers of record are active users of the agency, or an officer of another agency named by hand.");
                // An account with no first or last name has its email for a display name, which the report would show to
                // every reader and print; the choices leave such users out (GetOfficerChoicesQuery), and so does this.
                if (!user.HasName)
                    throw new DomainException("officers.user.unnamed", "That user's account has no name yet: an administrator adds it before they can be named an officer of record.");
                if (newlyNamed.Any(n => n.UserId == userId && n.Role == OfficerOfRecordRoles.Reporting))
                {
                    // The juvenile restriction is decided after the write, from the people's ages on the new date, so who
                    // qualifies for the report is not known yet: another user is named in a save that keeps the date. The
                    // refusal is the same whoever is named, so it tells the writer nothing of a colleague's access.
                    if (mayBecomeJuvenile)
                        throw new DomainException("officers.reporting.date-changed",
                            "Change when it happened and who the reporting officer is in separate saves: save the time first, then name the reporting officer.");
                    await EnsureMayReportAsync(db, incident, user, cancellationToken);
                }
                identities[userId] = new OfficerIdentity(user.DisplayName, badges.GetValueOrDefault(userId));
            }
        }

        var changes = IncidentOfficers.Apply(incident, current, desired, identities, me, _time.GetUtcNow().UtcDateTime);
        if (!changes.Any)
            return;
        db.OfficersOfRecord.RemoveRange(changes.Removed);
        db.OfficersOfRecord.AddRange(changes.Added);
        incident.NoteOfficersChanged(changes.Description!);
    }

    /// <summary>
    /// A reporting officer works on the report as its writer does: they hold <c>incident.write</c> in the agency, and on a
    /// restricted report they already qualify for what it carries (D21). One refusal for both, naming no restriction.
    /// </summary>
    private async Task EnsureMayReportAsync(IApplicationDbContext db, Incident incident, AgencyUserDto user, CancellationToken cancellationToken)
    {
        bool IsInRole(string role) => user.Roles.Contains(role, StringComparer.Ordinal);
        if (!roles!.IsGranted(incident.AgencyId, user.UserId, Permissions.IncidentWrite, IsInRole)
            || !await SeesRestrictionsAsync(db, incident, user.UserId, cancellationToken))
            throw new DomainException("officers.reporting.cannot-act",
                $"{user.DisplayName} cannot be the reporting officer: they may not work on this report.");
    }

    /// <summary>True when the report carries no restriction, or <paramref name="userId"/> qualifies for those it does.</summary>
    private async Task<bool> SeesRestrictionsAsync(IApplicationDbContext db, Incident incident, Guid userId, CancellationToken cancellationToken)
    {
        if (!await db.RestrictedRecords.AnyAsync(r => r.RecordId == incident.Id && r.Restrictions != 0, cancellationToken))
            return true;
        var access = await AccessOfAsync(db, incident, userId, cancellationToken);
        return await db.IncidentReadModels.Where(i => i.Id == incident.Id)
            .WhereRestrictionsAllow(access, i => i.Id, i => i.OwningUnitId)
            .AnyAsync(cancellationToken);
    }

    private async Task<RecordAccess> AccessOfAsync(IApplicationDbContext db, Incident incident, Guid userId, CancellationToken cancellationToken) =>
        (await userAccess!.ForAsync(incident.AgencyId, userId, cancellationToken))
        .WithRestrictionSources(db.RestrictedRecords, db.RecordAccessGrants, db.RecordAccessListEntries,
            recordUnits: new RecordUnitSources(db.IncidentReadModels, db.ArrestReadModels, db.CitationReadModels));

    /// <summary>
    /// The user saving, by their account's first and last name (a demo visitor's too; never the email an account with no
    /// name shows for one, which the report would print) and their badge in the agency.
    /// </summary>
    private async Task<OfficerIdentity> SelfAsync(IApplicationDbContext db, Guid agencyId, Guid me, CancellationToken cancellationToken)
    {
        var name = users is null ? null
            : (await users.GetNamesInJurisdictionAsync([me], tenant.GetJurisdictionId(), cancellationToken)).GetValueOrDefault(me);
        var badges = await BadgesAsync(db, agencyId, [me], cancellationToken);
        return new OfficerIdentity(string.IsNullOrWhiteSpace(name) ? "Unnamed user" : name, badges.GetValueOrDefault(me));
    }

    private static async Task<Dictionary<Guid, string?>> BadgesAsync(IApplicationDbContext db, Guid agencyId, IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        return await db.Personnel.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && ids.Contains(p.UserId) && p.BadgeNumber != null)
            .ToDictionaryAsync(p => p.UserId, p => p.BadgeNumber, cancellationToken);
    }
}
