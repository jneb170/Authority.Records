using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Printing;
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
    /// on the report has none to name, and neither has whom only a vehicle or an item on it names, as its driver or its owner. For a case nothing is named: the person only has to be on it.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> ToTakeOffAsync(
        IApplicationDbContext db, RecordAccess access, string disposition, string recordType, Guid recordId,
        Guid? personNameId, IReadOnlyList<Guid>? given, CancellationToken cancellationToken)
    {
        if (disposition is not (CourtOrders.Obliterate or CourtOrders.ReIdentify) || personNameId is not { } person
            || recordType is not (CourtOrders.IncidentRecord or CourtOrders.CaseRecord))
            return [];
        var names = await PersonAsync(db, access, person, cancellationToken);
        if (recordType == CourtOrders.CaseRecord)
            await RequireOnCaseAsync(db, access, recordId, names, cancellationToken);
        if (!CourtOrders.NeedsInvolvements(disposition, recordType))
            return [];
        var incidentId = recordId;
        var all = await EntriesAsync(db, access, incidentId, names, cancellationToken);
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
            {
                if (live.Count > 0)
                    throw new DomainException(CourtOrders.InvolvementCode, "The person named is on this report in no offender's role. Say which of their entries are taken off it.");
                // Before a vehicle or an item is asked about: what was stolen from them names them too, and carrying the order out would refuse the line at the very end.
                if (await IsCrimeDataVictimAsync(db, access, incidentId, names, cancellationToken))
                    throw new DomainException(CourtOrders.InvolvementCode, "The report's crime data lists the person as a victim, and no entry of theirs does. Take them off there first.");
                if (!await IsNamedByVehicleOrItemAsync(db, access, incidentId, names, cancellationToken))
                    throw new DomainException(CourtOrders.InvolvementCode, "The person named is not on this report.");
            }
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
    /// Of the incidents and the cases among <paramref name="records"/>, those with a victim whose name is kept from the caller (1.27); a case shows its
    /// report's people. What an order does with one follows from who is on it, and a line that takes a person out of it says who: neither is the
    /// caller's to decide or to read. And of the field contacts, those of <see cref="WithheldContactsAsync"/>. And of all three, those beside an arrest that
    /// is one itself (<see cref="BesideListingArrestsAsync"/>).
    /// </summary>
    /// <param name="withArrests">
    /// The arrests of such a report too: an order for mistaken identity says who is taken off one (D17), and whether somebody is on it is what a line
    /// would tell. Under any order an arrest that lists such a victim itself is one (<see cref="WithheldArrestsAsync"/>). A citation shows the true
    /// name on its own screens (the owner, 6 December 2026), so it is never one.
    /// </param>
    public static async Task<IReadOnlySet<Guid>> WithheldAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, IEnumerable<(string RecordType, Guid RecordId)> records,
        bool withArrests, CancellationToken cancellationToken)
    {
        var asked = records.Distinct().ToList();
        var own = await WithheldForTheirOwnAsync(db, user, access, asked, withArrests, cancellationToken);
        var beside = await BesideListingArrestsAsync(db, user, access, asked.Where(r => !own.Contains(r.RecordId)).ToList(), cancellationToken);
        return beside.Count == 0 ? own : own.Union(beside).ToHashSet();
    }

    /// <summary>
    /// Of <paramref name="records"/>, the incidents, the cases and the field contacts that are linked to an arrest the caller can open and that lists somebody to
    /// them by a pseudonym (<see cref="WithheldArrestsAsync"/>), whatever they show themselves. The search finds one by that arrest, so a row, a line or a
    /// set-aside of it says that the arrest is about the order's subject, though nothing is told of the arrest. It is one whoever the order is about and
    /// however the search came to it, or the answer would tell those apart. Beside an arrest the caller cannot open it is not one: that would tell them that
    /// the arrest is there.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> BesideListingArrestsAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, IReadOnlyList<(string RecordType, Guid RecordId)> records,
        CancellationToken cancellationToken)
    {
        var byType = records.ToLookup(r => r.RecordType, r => r.RecordId);
        var reportOf = byType[CourtOrders.IncidentRecord].Select(id => (RecordId: id, IncidentId: id))
            .Concat((await IncidentsOfAsync(db, access, byType[CourtOrders.CaseRecord].ToList(), cancellationToken)).Select(c => (RecordId: c.Key, IncidentId: c.Value)))
            .ToList();
        var contactIds = byType[CourtOrders.FieldContactRecord].ToList();
        if ((reportOf.Count == 0 && contactIds.Count == 0) || await CourtOrderRules.SeesEveryVictimAsync(db, user, access, cancellationToken))
            return new HashSet<Guid>();

        var linked = new List<(Guid RecordId, Guid ArrestId)>();
        if (reportOf.Count > 0)
        {
            var arrestsOn = (await CourtOrderSealing.LinkedAsync(db, access, reportOf.Select(r => r.IncidentId).Distinct().ToList(), cancellationToken))
                .Where(l => l.RecordType == CourtOrders.ArrestRecord).ToLookup(l => l.IncidentId, l => l.RecordId);
            linked.AddRange(reportOf.SelectMany(r => arrestsOn[r.IncidentId].Select(arrestId => (r.RecordId, arrestId))));
        }
        if (contactIds.Count > 0)
            linked.AddRange((await db.FieldContacts.AsNoTracking().WhereReadableDeletedOrNot(access).Where(c => contactIds.Contains(c.Id))
                    .SelectMany(c => c.Links).Where(l => l.RecordType == InvolvementOwnerTypes.Arrest)
                    .Select(l => new { l.FieldContactId, l.RecordId }).ToListAsync(cancellationToken))
                .Select(l => (l.FieldContactId, l.RecordId)));
        var listing = await WithheldArrestsAsync(db, user, access, linked.Select(l => l.ArrestId).Distinct().ToList(), cancellationToken);
        if (listing.Count == 0)
            return listing;
        var opened = await CourtOrderRules.ReadableIdsAsync(db, access, CourtOrders.ArrestRecord, listing.ToList(), cancellationToken);
        return linked.Where(l => opened.Contains(l.ArrestId)).Select(l => l.RecordId).ToHashSet();
    }

    /// <summary>As <see cref="WithheldAsync"/>, for what each record shows itself: what a refusal may say of it.</summary>
    public static async Task<IReadOnlySet<Guid>> WithheldForTheirOwnAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, IEnumerable<(string RecordType, Guid RecordId)> records,
        bool withArrests, CancellationToken cancellationToken)
    {
        var byType = records.ToLookup(r => r.RecordType, r => r.RecordId);
        var incidentsOf = byType[CourtOrders.IncidentRecord].Distinct().ToDictionary(id => id, id => new List<Guid> { id });
        foreach (var (caseId, incidentId) in await IncidentsOfAsync(db, access, byType[CourtOrders.CaseRecord].Distinct().ToList(), cancellationToken))
            incidentsOf[caseId] = [incidentId];
        var arrestIds = byType[CourtOrders.ArrestRecord].Distinct().ToList();
        if (withArrests)
            foreach (var (arrestId, incidents) in await PrintPseudonyms.IncidentsOfArrestsAsync(db, arrestIds, cancellationToken))
                incidentsOf[arrestId] = incidents;
        var screens = await ScreenPseudonyms.LoadAsync(db, user, incidentsOf.Values.SelectMany(i => i).Cast<Guid?>(), cancellationToken);
        return incidentsOf.Where(r => !screens.For(r.Value.Cast<Guid?>()).SeesTrueName).Select(r => r.Key)
            .Concat(withArrests ? [] : await WithheldArrestsAsync(db, user, access, arrestIds, cancellationToken))
            .Concat(await WithheldContactsAsync(db, user, access, byType[CourtOrders.FieldContactRecord].Distinct().ToList(), cancellationToken))
            .ToHashSet();
    }

    /// <summary>
    /// Of the arrests <paramref name="arrestIds"/>, those whose own list of people shows somebody to the caller by a pseudonym: a victim of a report the
    /// arrest is on, put on the arrest in a role of their own (the owner's yes of 24 December 2026), or named by a vehicle or an item on it. The search finds an arrest by anybody on it, so a
    /// row, a line or a set-aside of it on an order about that victim says that they are on it, and the arrest's page, which names everybody else, then
    /// says by elimination whom the pseudonym stands for. It is one whoever the order is about, the one arrested included, or the answer would tell
    /// them apart; a line or a row is a judgement about who is on the arrest, and this caller is not shown all of them. An arrest that lists no such
    /// person is not one, whatever report it is on: an order that is not for mistaken identity takes it as it is, and tells of the one arrested alone.
    /// </summary>
    /// <remarks>
    /// The same test as the list itself (<c>GetReportPersonsHandler</c>): the entry's name record, or the name and date of birth that the arrest copied,
    /// against the pseudonyms in force on the arrest's reports. An entry that ended is not shown there and is not asked about here. A vehicle and an item on the
    /// arrest show whoever drove or owned them by the same pseudonym (<c>GetReportVehiclesHandler</c>, <c>GetReportPropertyHandler</c>), and the search finds
    /// the arrest by them too. It is one for whoever may not read vehicles or property as well: they are not told why it was found.
    /// </remarks>
    public static async Task<IReadOnlySet<Guid>> WithheldArrestsAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, IReadOnlyList<Guid> arrestIds, CancellationToken cancellationToken)
    {
        var withheld = new HashSet<Guid>();
        if (arrestIds.Count == 0)
            return withheld;
        var listed = await ListedOnAsync(db, access, InvolvementOwnerTypes.Arrest, arrestIds, cancellationToken);
        var driversAndOwners = (await CourtOrderDriversAndOwners.OnAsync(db, access, InvolvementOwnerTypes.Arrest, arrestIds, cancellationToken))
            .ToLookup(x => x.RecordId, x => x.NameId);
        var naming = listed.Select(a => a.Key).Union(driversAndOwners.Select(a => a.Key)).ToList();
        if (naming.Count == 0)
            return withheld;
        var incidentsOf = await PrintPseudonyms.IncidentsOfArrestsAsync(db, naming, cancellationToken);
        var screens = await ScreenPseudonyms.LoadAsync(db, user, incidentsOf.Values.SelectMany(i => i).Cast<Guid?>(), cancellationToken,
            asking: driversAndOwners.SelectMany(a => a).Cast<Guid?>());
        if (screens.IsEmpty)
            return withheld;
        foreach (var arrestId in naming)
        {
            var screen = screens.For(incidentsOf[arrestId].Cast<Guid?>());
            if (!screen.SeesTrueName
                && (listed[arrestId].Any(p => screen.PersonWithoutReveal(p.NameId, p.Name, p.DateOfBirth) is not null)
                    || driversAndOwners[arrestId].Any(name => screen.PersonWithoutReveal(name) is not null)))
                withheld.Add(arrestId);
        }
        return withheld;
    }

    /// <summary>
    /// The people whom each of the arrests or the citations <paramref name="recordIds"/> lists in a role of their own, as it copied them. An entry that ended is not among them.
    /// </summary>
    public static async Task<ILookup<Guid, (Guid NameId, string? Name, DateTime? DateOfBirth)>> ListedOnAsync(
        IApplicationDbContext db, RecordAccess access, string recordType, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken) =>
        (await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == recordType && recordIds.Contains(x.OwnerId) && x.UnlinkedAtUtc == null && !x.IsDeleted)
            .Select(x => new
            {
                x.OwnerId, x.NameId,
                First = x.Snapshot != null ? x.Snapshot.FirstName : null,
                Middle = x.Snapshot != null ? x.Snapshot.MiddleName : null,
                Last = x.Snapshot != null ? x.Snapshot.LastOrBusinessName : null,
                DateOfBirth = x.Snapshot != null ? x.Snapshot.DateOfBirth : null,
            }).ToListAsync(cancellationToken))
        .ToLookup(x => x.OwnerId, x => (x.NameId, ScreenSubstitution.PrintedName(x.First, x.Middle, x.Last), x.DateOfBirth));

    /// <summary>
    /// Of the field contacts <paramref name="contactIds"/>, those whose own page keeps something from the caller: someone on it, a vehicle that leads back to
    /// them, or their details in a text or on somebody else's copy (the owner's ruling of 24 December 2026). The search finds a contact by a person on it, or by an arrest or a citation of
    /// theirs that the contact may be linked to unseen, so to say that it is about the order's subject would say whom the page keeps back. It is one
    /// whoever else the subject may be, or the answer would tell them apart. A contact that keeps nothing back is not one, whatever report
    /// it is linked to: the caller may be unable to open that report, and would learn that it has a victim to protect.
    /// </summary>
    /// <param name="contactIds">Of those the caller cannot open none is returned: that is asked apart.</param>
    public static async Task<IReadOnlySet<Guid>> WithheldContactsAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, IReadOnlyList<Guid> contactIds, CancellationToken cancellationToken) =>
        contactIds.Count == 0
            ? new HashSet<Guid>()
            : await FieldContactPseudonyms.WithholdingAsync(db, user,
                db.FieldContacts.AsNoTracking().WhereReadableDeletedOrNot(access).Where(c => contactIds.Contains(c.Id)), cancellationToken);

    /// <summary>
    /// A case lists nobody itself, so a line on one that names the wrong person would take nothing out of it and say so to nobody. The person has a
    /// filing in it, or is on its report as far as the caller can open that: for what they cannot open, the answer is the same.
    /// </summary>
    private static async Task RequireOnCaseAsync(
        IApplicationDbContext db, RecordAccess access, Guid caseId, IReadOnlySet<Guid> names, CancellationToken cancellationToken)
    {
        if (await db.CaseFilings.AsNoTracking().AnyAsync(f => f.CaseId == caseId && names.Contains(f.DefendantNameId), cancellationToken))
            return;
        var incidentId = (await IncidentsOfAsync(db, access, [caseId], cancellationToken)).GetValueOrDefault(caseId);
        if ((await CourtOrderRules.ReadableIdsAsync(db, access, CourtOrders.IncidentRecord, [incidentId], cancellationToken)).Contains(incidentId)
            && ((await EntriesAsync(db, access, incidentId, names, cancellationToken)).Count > 0
                || await IsConcernedAsync(db, access, incidentId, names, cancellationToken)
                || await IsNamedByVehicleOrItemAsync(db, access, incidentId, names, cancellationToken)))
            return;
        throw new DomainException(CourtOrders.InvolvementCode, "The person named is not on this case or its report, as far as you can open them.");
    }

    /// <summary>The cases of <paramref name="incidentIds"/>, read to decide.</summary>
    public static async Task<IReadOnlyList<Guid>> CasesOfAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> incidentIds, CancellationToken cancellationToken) =>
        incidentIds.Count == 0
            ? []
            : await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => incidentIds.Contains(c.IncidentId)).Select(c => c.Id).ToListAsync(cancellationToken);

    /// <summary>The report of each of <paramref name="caseIds"/>.</summary>
    public static async Task<IReadOnlyDictionary<Guid, Guid>> IncidentsOfAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> caseIds, CancellationToken cancellationToken) =>
        caseIds.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => caseIds.Contains(c.Id))
                .Select(c => new { c.Id, c.IncidentId }).ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);

    /// <summary>The person's entries on a report, those that ended among them.</summary>
    private static async Task<List<(Guid Id, Guid RoleId, bool IsLive)>> EntriesAsync(
        IApplicationDbContext db, RecordAccess access, Guid incidentId, IReadOnlySet<Guid> names, CancellationToken cancellationToken) =>
        (await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == incidentId && names.Contains(x.NameId))
            .Select(x => new { x.Id, x.RoleId, IsLive = x.UnlinkedAtUtc == null && !x.IsDeleted }).ToListAsync(cancellationToken))
        .Select(x => (x.Id, x.RoleId, x.IsLive)).ToList();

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

    /// <summary>
    /// Whether a vehicle or an item on the report names the person as who drove or owned it, one that was taken off the report since among them: of a report the
    /// caller may open, and of what on it they may read.
    /// </summary>
    private static async Task<bool> IsNamedByVehicleOrItemAsync(
        IApplicationDbContext db, RecordAccess access, Guid incidentId, IReadOnlySet<Guid> names, CancellationToken cancellationToken) =>
        (await CourtOrderDriversAndOwners.OnAsync(db, access, InvolvementOwnerTypes.Incident, [incidentId], cancellationToken, withEnded: true))
            .Any(x => names.Contains(x.NameId) && access.MayBeTold(x.ByVehicle))
        && (await CourtOrderRules.ReadableIdsAsync(db, access, CourtOrders.IncidentRecord, [incidentId], cancellationToken)).Contains(incidentId);

    /// <summary>Whether the report's crime data lists the person as a victim, of a report the caller may open.</summary>
    private static Task<bool> IsCrimeDataVictimAsync(
        IApplicationDbContext db, RecordAccess access, Guid incidentId, IReadOnlySet<Guid> names, CancellationToken cancellationToken) =>
        db.Incidents.AsNoTracking().WhereReadableDeletedOrNot(access)
            .AnyAsync(i => i.Id == incidentId && i.Victims.Any(v => v.NameId != null && names.Contains(v.NameId.Value)), cancellationToken);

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
        var survivorOf = await SurvivorsAsync(db, access, nameIds, cancellationToken);
        var standing = await CourtOrderCandidateSearch.NamesStandingForAsync(db, access, survivorOf.Values.Distinct().ToList(), cancellationToken);
        var bySurvivor = standing.ToLookup(n => n.Value, n => n.Key);
        return survivorOf.SelectMany(s => bySurvivor[s.Value].Append(s.Key).Append(s.Value).Distinct().Select(name => (Named: s.Key, Name: name)))
            .ToLookup(x => x.Named, x => x.Name);
    }

    /// <summary>Each of <paramref name="nameIds"/> with the name record of that person today: itself, or the one it was merged into.</summary>
    public static async Task<IReadOnlyDictionary<Guid, Guid>> SurvivorsAsync(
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
        return survivorOf;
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
