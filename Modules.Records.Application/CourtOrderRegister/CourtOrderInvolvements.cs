using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// The entries of a person on a report that stays (D14, D17): what "take them out of it" means is decided here, once, for the line that
/// names the entries and for the person the line names.
/// </summary>
public static class CourtOrderInvolvements
{
    /// <summary>
    /// The entries a line takes off the report (<see cref="CourtOrders.NeedsInvolvements"/>), or none for a line that takes none. An
    /// offender's role is what the order erases, so every live one of the person's goes: left out, <paramref name="given"/> is those, and a
    /// list without one of them is refused. The same person as a victim or a witness stays unless the list names it. An entry that was taken off
    /// the report before, or ended when the person's role was changed, is history of it. As an offender it goes with the order whatever the list
    /// says, and stands for the person who is on the report now as a witness alone; any other is named only for one who is on the report no
    /// other way. An empty list says that none of the person's entries goes: whom only an arrest, a citation or the crime data makes an offender
    /// on the report has none to name.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> ToTakeOffAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, string disposition, string recordType, Guid incidentId,
        Guid? personNameId, IReadOnlyList<Guid>? given, CancellationToken cancellationToken)
    {
        if (!CourtOrders.NeedsInvolvements(disposition, recordType) || personNameId is not { } person)
            return [];
        // Before anything of the person is read, and the same whoever is named: a guess at a hidden victim is never confirmed (1.27).
        if ((await WithheldAsync(db, user, [incidentId], cancellationToken)).Count > 0)
            throw new DomainException(CourtOrders.InvolvementCode,
                "A victim on this report has a pseudonym. Only a user who may see the victim's name can take a person out of it.");
        var names = await PersonAsync(db, access, person, cancellationToken);
        var all = await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == incidentId && names.Contains(x.NameId))
            .Select(x => new { x.Id, x.RoleId, IsLive = x.UnlinkedAtUtc == null && !x.IsDeleted }).ToListAsync(cancellationToken);
        var offenderRoles = await OffenderRolesAsync(db, all.Select(x => x.RoleId).Distinct().ToList(), cancellationToken);
        var live = all.Where(x => x.IsLive).Select(x => x.Id).ToList();
        var asOffender = all.Where(x => x.IsLive && offenderRoles.Contains(x.RoleId)).Select(x => x.Id).ToList();
        var wasOffender = all.Where(x => !x.IsLive && offenderRoles.Contains(x.RoleId)).Select(x => x.Id).ToList();
        if (given is not { Count: > 0 })
        {
            if (given is null && asOffender.Count > 0)
                return asOffender;
            if (live.Count == 0 && all.Count > 0)
                return all.Select(x => x.Id).ToList();
            if (given is null && wasOffender.Count > 0)
                return wasOffender;
            if (asOffender.Count + wasOffender.Count == 0
                && ((given is null && live.Count > 0) || !await IsConcernedAsync(db, access, incidentId, names, cancellationToken)))
                throw new DomainException(CourtOrders.InvolvementCode, live.Count == 0
                    ? "The person named is not on this report."
                    : "The person named is on this report in no offender's role. Say which of their entries are taken off it.");
            if (given is null)
                return [];
        }
        if (given.Except(IsGone(live, given) ? all.Select(x => x.Id) : live.Concat(wasOffender)).Any())
            throw new DomainException(CourtOrders.InvolvementCode, "An entry given is not one of this person's on this report.");
        if (asOffender.Except(given).Any())
            throw new DomainException(CourtOrders.InvolvementCode,
                "Every entry of the person in an offender's role is taken off the report. Add those the list leaves out.");
        return given;
    }

    /// <summary>
    /// Of <paramref name="incidentIds"/>, the reports with a victim whose name is kept from the caller (1.27). A line that takes a person out of one
    /// says who is on it, so it is nothing for them to write, read or confirm.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> WithheldAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        var screens = await ScreenPseudonyms.LoadAsync(db, user, incidentIds.Cast<Guid?>(), cancellationToken);
        return incidentIds.Where(id => !screens.For(id).SeesTrueName).ToHashSet();
    }

    /// <summary>
    /// Whether the report is about the person though no entry says so: arrested or cited on it, or an offender in its crime data. Of the arrests and
    /// citations the caller may open: that there is another is not told by what is refused here.
    /// </summary>
    private static async Task<bool> IsConcernedAsync(
        IApplicationDbContext db, RecordAccess access, Guid incidentId, IReadOnlySet<Guid> names, CancellationToken cancellationToken) =>
        await db.Arrests.AsNoTracking().WhereReadableDeletedOrNot(access).AnyAsync(a => a.NameId != null && names.Contains(a.NameId.Value)
            && (a.PrimaryIncidentId == incidentId || db.IncidentArrestLinks.Any(l => l.ArrestId == a.Id && l.IncidentId == incidentId)), cancellationToken)
        || await db.Citations.AsNoTracking().WhereReadableDeletedOrNot(access).AnyAsync(c => c.DefendantNameId != null && names.Contains(c.DefendantNameId.Value)
            && db.IncidentCitationLinks.Any(l => l.CitationId == c.Id && l.IncidentId == incidentId), cancellationToken)
        || await db.Incidents.AsNoTracking().WhereReadableDeletedOrNot(access).AnyAsync(i => i.Id == incidentId
            && i.Offenders.Any(o => o.NameId != null && names.Contains(o.NameId.Value)), cancellationToken);

    /// <summary>Whether a line that names these entries leaves the person on the report no way at all, of those that are on it now.</summary>
    public static bool IsGone(IEnumerable<Guid> live, IEnumerable<Guid> named) => !live.Except(named).Any();

    /// <summary>
    /// Every name record that is the person <paramref name="nameId"/> stands for: the record it was merged into, and all merged into that.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> PersonAsync(
        IApplicationDbContext db, RecordAccess access, Guid nameId, CancellationToken cancellationToken) =>
        (await PeopleAsync(db, access, [nameId], cancellationToken))[nameId].ToHashSet();

    /// <summary>For each of <paramref name="nameIds"/>, every name record of that person (<see cref="PersonAsync"/>).</summary>
    public static async Task<ILookup<Guid, Guid>> PeopleAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var survivorOf = nameIds.Distinct().ToDictionary(id => id, id => id);
        // A merge into a record that was merged itself is moved to the one that stands, so a chain is short; a loop ends here.
        for (var round = 0; round < MaxMerges; round++)
        {
            var at = survivorOf.Values.Distinct().ToList();
            var into = await db.Names.AsNoTracking().ReadToDecide(access).Where(n => at.Contains(n.Id) && n.MergedIntoNameId != null)
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value }).ToDictionaryAsync(n => n.Id, n => n.Into, cancellationToken);
            if (into.Count == 0)
                break;
            foreach (var (id, survivor) in survivorOf.ToList())
                survivorOf[id] = into.GetValueOrDefault(survivor, survivor);
        }
        var standing = await CourtOrderCandidateSearch.NamesStandingForAsync(db, access, survivorOf.Values.Distinct().ToList(), cancellationToken);
        var bySurvivor = standing.ToLookup(n => n.Value, n => n.Key);
        return survivorOf.SelectMany(s => bySurvivor[s.Value].Append(s.Key).Append(s.Value).Distinct().Select(name => (Named: s.Key, Name: name)))
            .ToLookup(x => x.Named, x => x.Name);
    }

    /// <summary>
    /// Which of <paramref name="roleIds"/> are an offender's (Suspect, Arrestee, one an agency added): whatever is not a role the
    /// pseudonym rules know as somebody else's, as the candidate search and the release copy decide.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> OffenderRolesAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> roleIds, CancellationToken cancellationToken)
    {
        var roles = await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(x => roleIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Value, cancellationToken);
        return roleIds.Where(id => roles.GetValueOrDefault(id) is not { } role || !VictimPseudonyms.NonOffenderRoles.Contains(role)).ToHashSet();
    }

    private const int MaxMerges = 100;
}
