using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>A line of another order on a record that stays, out of which the order that is being carried out takes somebody.</summary>
/// <param name="Names">Every name record of whoever is taken out: what the line kept of one of them (B7) goes.</param>
/// <param name="IsTheirs">
/// Whether that is the person the other order is about: null where the register cannot be certain, and somebody has to say (<see cref="CourtOrder.SettlePerson"/>).
/// </param>
public sealed record CourtOrderPersonOutOf(Guid OrderId, Guid LineId, IReadOnlySet<Guid> Names, bool? IsTheirs);

/// <summary>
/// Whom the agency's other orders are about, on the records an order takes a person out of (roadmap 1.20 PR 10c; the owner's decision of 30 December 2026). An
/// earlier order that restricts or seals such a record then forgets that person, and never anybody else.
/// </summary>
public static class CourtOrderPeopleOut
{
    /// <summary>
    /// Read before anything is deleted, in system mode, with the records held: afterwards nothing says who was on them. A line that names its person is held
    /// against whoever is taken out, by the name records merged with theirs. Any other order has only what was typed of its subject. That is the person who is taken
    /// out where the name index matches them to it, by the rules the search for its records goes by, under the same first and last name and with the date of birth that was
    /// typed, and it matches nobody else on that record. It is somebody else where it matches only others there, one of them of the same name. In every other case the register
    /// cannot tell: a father and a son of one name, twins, a nickname, no date of birth, a name since changed.
    /// </summary>
    /// <param name="names">By line of <paramref name="order"/>, every name record of whoever it takes out of its record.</param>
    /// <param name="filingsGone">The filings that the order deletes, or that are against somebody else from now on: none of them says any more who is on its report.</param>
    public static async Task<IReadOnlyList<CourtOrderPersonOutOf>> ReadAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, ILookup<Guid, Guid> names, IReadOnlyCollection<Guid> filingsGone, CancellationToken cancellationToken)
    {
        var taken = order.ScopeLines.Where(l => CourtOrders.TakesPersonOut(l.Disposition) && names[l.Id].Any())
            .ToDictionary(l => (l.RecordType, l.RecordId), l => names[l.Id].ToHashSet());
        await AddReportsOfArrestsAsync(db, access, order, names, filingsGone, taken, cancellationToken);
        if (taken.Count == 0)
            return [];
        var reportOf = await WithCasesAsync(db, access, order, filingsGone, taken, cancellationToken);
        var ids = taken.Keys.Select(r => r.RecordId).ToList();
        var others = await db.CourtOrders.AsNoTracking()
            .Where(o => o.AgencyId == order.AgencyId && o.Id != order.Id && o.ScopeLines.Any(l => ids.Contains(l.RecordId) && l.EndedAs != CourtOrders.EndedAsRemoved))
            .OrderBy(o => o.Id).ToListAsync(cancellationToken);
        // An open order that takes something away is told by its own steps that somebody is not on a record any more. One that only marks its records, or lets somebody
        // see them, is told by nothing, so it is looked at now, while the person is still there.
        others.RemoveAll(o => o.CarriedOutAtUtc is null && o.IsOpen && CourtOrders.TakesAway(o.Effect));
        if (others.Count == 0)
            return [];

        // Whoever is on a report by an arrest or a citation alone is there too: linking one puts nobody on the report's own list.
        var reports = ids.Concat(reportOf.Values).Distinct().ToList();
        var linked = (await CourtOrderSealing.LinkedAsync(db, access, reports, cancellationToken, evenSealed: true)).ToLookup(l => l.IncidentId, l => l.RecordId);
        var on = await CourtOrderNameFieldReading.NamesOnAsync(
            db, reports.Concat(linked.SelectMany(l => l)).Distinct().ToList(), cancellationToken, filingsLeftOut: filingsGone);
        var known = await KnownAsAsync(db, access, on.Values.Concat(taken.Values).SelectMany(n => n).Distinct().ToList(), cancellationToken);

        var found = new List<CourtOrderPersonOutOf>();
        foreach (var other in others)
        {
            IReadOnlySet<Guid>? subject = null;
            var typed = TypedNames(other.SubjectName);
            bool IsNamedSo(Guid name) => known.TryGetValue(name, out var person) && person.IsNamed(typed);
            foreach (var line in other.ScopeLines.Where(l => !l.IsEndedAsRemoved && taken.ContainsKey((l.RecordType, l.RecordId))))
            {
                var gone = taken[(line.RecordType, line.RecordId)];
                bool? isTheirs;
                if (line.PersonNameId is { } person)
                    isTheirs = gone.Contains(person);
                else if (line.IsPersonOut)
                    isTheirs = false;
                // The register no longer knows the person of such an order, and only what was typed on the line can still speak of them. Of one that was written again from the
                // journal it does not know them yet: whoever is taken out can be the one its paper names, so somebody has to say before that name is typed in
                // (EnterCourtOrderDetailsCommand).
                else if (other.SubjectName.Length == 0)
                    isTheirs = line.HasTypedRetention || other.LacksDetails ? null : false;
                else
                {
                    subject ??= await CourtOrderCandidateSearch.PersonAsync(db, access, other.JurisdictionId, other, cancellationToken, evenSealed: true);
                    var record = reportOf.GetValueOrDefault(line.RecordId, line.RecordId);
                    var alike = linked[record].Append(record).SelectMany(r => on[r]).Where(n => subject.Contains(n) && !gone.Contains(n)).ToHashSet();
                    isTheirs = !gone.Overlaps(subject) ? (alike.Any(IsNamedSo) ? false : (bool?)null)
                        : alike.Count == 0 && other.SubjectDateOfBirth is { } birth && gone.Any(IsNamedSo)
                          && gone.Any(n => subject.Contains(n) && known.TryGetValue(n, out var p) && p.Birth == birth) ? true
                        : null;
                }
                found.Add(new CourtOrderPersonOutOf(other.Id, line.Id, gone, isTheirs));
            }
        }
        return found;
    }

    /// <summary>
    /// The lines of <paramref name="order"/> on whose record somebody of this name is now, as it is typed for an order that names nobody yet
    /// (<see cref="EnterCourtOrderDetailsCommand"/>): on the record itself, on an arrest or a citation of a report, or on a case's report. The same first and last name, an alias
    /// counts, and the same date of birth where one is typed: nobody who is only alike, since the register would then name a person whom a later order took out of these records.
    /// Where a line says whom it is about, by the name record the journal has, that is who was typed, or none of them is found.
    /// </summary>
    /// <remarks>
    /// Only what the caller is shown is read (<see cref="ShownOnAsync"/>). The answer comes back as the entry that is taken or refused, and as the question that a line left
    /// out raises: a person who is on a record by an arrest that is closed to them is for both as one who is not on it.
    /// </remarks>
    public static async Task<IReadOnlySet<Guid>> LinesWithAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, string subjectName, DateOnly? dateOfBirth, CancellationToken cancellationToken)
    {
        var typed = TypedNames(subjectName);
        var lines = order.ScopeLines.Where(l => !l.IsEndedAsRemoved && !l.IsPersonOut).ToList();
        var reportOf = await CourtOrderInvolvements.IncidentsOfAsync(
            db, access, lines.Where(l => l.RecordType == CourtOrders.CaseRecord).Select(l => l.RecordId).ToList(), cancellationToken);
        Guid RecordOf(CourtOrderScopeLine line) => reportOf.GetValueOrDefault(line.RecordId, line.RecordId);
        var records = lines.Select(RecordOf).Distinct().ToList();
        var shown = await ShownOnAsync(db, access, records, cancellationToken);
        // Once another order took somebody out of a record, whoever is still on it in no offender's role can be the one it took out, whom the agency left there as a victim or a
        // witness; and without a date of birth nothing tells a son from the father it took out.
        var others = (await db.CourtOrders.AsNoTracking()
                .Where(o => o.AgencyId == order.AgencyId && o.Id != order.Id && o.CarriedOutAtUtc != null && o.ScopeLines.Any(l => records.Contains(l.RecordId)))
                .ToListAsync(cancellationToken))
            .SelectMany(o => o.ScopeLines).Where(l => CourtOrders.TakesPersonOut(l.Disposition)).Select(l => l.RecordId).ToHashSet();
        // So it is where a later order left this one's line in doubt (ReadAsync), which the journal keeps: after another restore the register need not have that order any more.
        bool WasTakenOutOf(CourtOrderScopeLine line) => line.IsPersonInDoubt || others.Contains(RecordOf(line));

        var named = lines.Select(l => l.PersonNameId).OfType<Guid>().ToHashSet();
        var person = await CourtOrderNameFieldReading.PeopleAsync(db, shown.SelectMany(r => r).Select(p => p.NameId).Concat(named).ToHashSet(), cancellationToken);
        var known = await KnownAsAsync(db, access, [.. await CourtOrderRules.ReadableIdsAsync(
            db, access, CourtOrders.NameRecord, person.Values.SelectMany(n => n).Distinct().ToList(), cancellationToken)], cancellationToken);
        var closed = (await ClosedNameDetails.IdsAsync(db, order.JurisdictionId, known.Keys, cancellationToken)).ToHashSet();
        bool IsTyped(Guid name) => person[name].Any(n => known.TryGetValue(n, out var p) && p.IsNamed(typed, closed) && (dateOfBirth is null || p.Birth == dateOfBirth));

        // The journal's word, which a later order's own steps correct (PersonOut), is better than any look at the record.
        var about = named.Where(IsTyped).SelectMany(n => person[n]).ToHashSet();
        if (named.Count > 0 && about.Count == 0)
            return new HashSet<Guid>();
        bool IsOn(CourtOrderScopeLine line) => line.PersonNameId is { } name
            ? about.Contains(name)
            : shown[RecordOf(line)].Any(p => (named.Count > 0 ? about.Contains(p.NameId) : IsTyped(p.NameId))
                                             && (!WasTakenOutOf(line) || (p.AsOffender && dateOfBirth is not null)));
        return lines.Where(IsOn).Select(l => l.Id).ToHashSet();
    }

    /// <summary>
    /// Who is on each of these records now, as far as the caller is shown it: in a role, in the crime data, as the one arrested or cited, on an arrest or a citation of a report
    /// that they can open, as the one whom a vehicle or an item names where they read those, or as whom a filing is against on a case that they can open. And whether that is as an
    /// offender. The caller can open the records themselves, and is kept from no victim's name.
    /// </summary>
    private static async Task<ILookup<Guid, (Guid NameId, bool AsOffender)>> ShownOnAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> records, CancellationToken cancellationToken)
    {
        var on = new List<(Guid Record, Guid NameId, bool AsOffender)>();
        var linked = await CourtOrderSealing.LinkedAsync(db, access, records, cancellationToken);
        var opened = await CourtOrderRules.ReadableAmongAsync(db, access, linked.Select(l => (l.RecordType, l.RecordId)), cancellationToken);
        var at = linked.Where(l => opened.Contains((l.RecordType, l.RecordId))).Select(l => (Record: l.IncidentId, On: l.RecordId))
            .Concat(records.Select(r => (Record: r, On: r))).ToLookup(x => x.On, x => x.Record);
        var ids = at.Select(x => x.Key).ToList();
        void Add(Guid where, Guid? name, bool asOffender)
        {
            if (name is { } id)
                on.AddRange(at[where].Select(record => (record, id, asOffender)));
        }

        var entries = await db.NameInvolvements.AsNoTracking().Where(x => ids.Contains(x.OwnerId) && x.UnlinkedAtUtc == null)
            .Select(x => new { x.OwnerId, x.NameId, x.RoleId }).ToListAsync(cancellationToken);
        var offenders = await CourtOrderInvolvements.OffenderRolesAsync(db, entries.Select(x => x.RoleId).Distinct().ToList(), cancellationToken);
        foreach (var x in entries)
            Add(x.OwnerId, x.NameId, offenders.Contains(x.RoleId));
        foreach (var a in await db.Arrests.AsNoTracking().WhereReadableDeletedOrNot(access).Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.NameId }).ToListAsync(cancellationToken))
            Add(a.Id, a.NameId, asOffender: true);
        foreach (var c in await db.Citations.AsNoTracking().WhereReadableDeletedOrNot(access).Where(c => ids.Contains(c.Id)).Select(c => new { c.Id, c.DefendantNameId }).ToListAsync(cancellationToken))
            Add(c.Id, c.DefendantNameId, asOffender: true);
        foreach (var o in await db.Incidents.AsNoTracking().WhereReadableDeletedOrNot(access).Where(i => records.Contains(i.Id))
                     .SelectMany(i => i.Offenders, (i, o) => new { i.Id, o.NameId }).ToListAsync(cancellationToken))
            Add(o.Id, o.NameId, asOffender: true);
        foreach (var v in await db.Incidents.AsNoTracking().WhereReadableDeletedOrNot(access).Where(i => records.Contains(i.Id))
                     .SelectMany(i => i.Victims, (i, v) => new { i.Id, v.NameId }).ToListAsync(cancellationToken))
            Add(v.Id, v.NameId, asOffender: false);
        foreach (var p in await db.FieldContacts.AsNoTracking().WhereReadableDeletedOrNot(access).Where(c => records.Contains(c.Id))
                     .SelectMany(c => c.Persons, (c, p) => new { c.Id, p.NameId }).ToListAsync(cancellationToken))
            Add(p.Id, p.NameId, asOffender: false);
        foreach (var type in new[] { InvolvementOwnerTypes.Incident, InvolvementOwnerTypes.Arrest, InvolvementOwnerTypes.Citation })
            foreach (var x in (await CourtOrderDriversAndOwners.OnAsync(db, access, type, ids, cancellationToken)).Where(x => access.MayBeTold(x.ByVehicle)))
                Add(x.RecordId, x.NameId, asOffender: false);
        if (access.CanReadCases)
        {
            var filings = await db.CaseFilings.AsNoTracking().WhereArrestOpenTo(access).Where(f => records.Contains(f.IncidentId) && f.DiscardedAtUtc == null)
                .Select(f => new { f.CaseId, f.IncidentId, f.DefendantNameId }).ToListAsync(cancellationToken);
            // A filing is shown on its case alone, and a case can be closed to somebody to whom its report is open (their case scope).
            var cases = await CourtOrderRules.ReadableIdsAsync(db, access, CourtOrders.CaseRecord, filings.Select(f => f.CaseId).Distinct().ToList(), cancellationToken);
            foreach (var f in filings.Where(f => cases.Contains(f.CaseId)))
                Add(f.IncidentId, f.DefendantNameId, asOffender: true);
        }
        return on.Distinct().ToLookup(x => x.Record, x => (x.NameId, x.AsOffender));
    }

    /// <summary>The first and last names that a full name can be read as, as they are compared.</summary>
    private static HashSet<(string Last, string First)> TypedNames(string fullName) =>
        CourtOrderCandidateSearch.Readings(fullName).Where(r => r.First is not null).Select(r => (MatchNormalizer.Name(r.Last), MatchNormalizer.Name(r.First))).ToHashSet();

    /// <summary>
    /// Whoever is on a report by an arrest or a citation alone is on it no more once the order removes that, or puts somebody else in their place on it: nothing is left on the
    /// report that says who they were, whether or not the order names the report. Not where anything else on the report still names them: another arrest, a role, a vehicle, a
    /// filing that stays. One that goes with the arrest does not.
    /// </summary>
    /// <param name="taken">By record, whom the order takes out of it. The reports are added.</param>
    private static async Task AddReportsOfArrestsAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, ILookup<Guid, Guid> names, IReadOnlyCollection<Guid> filingsGone,
        Dictionary<(string RecordType, Guid RecordId), HashSet<Guid>> taken, CancellationToken cancellationToken)
    {
        var gone = order.ScopeLines.Where(l => l.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord && CourtOrders.TakesAway(l.Disposition) && names[l.Id].Any())
            .ToDictionary(l => l.RecordId, l => names[l.Id].ToHashSet());
        var removed = order.ScopeLines.Where(l => l.Disposition == CourtOrders.Remove).Select(l => l.RecordId).ToHashSet();
        var reports = (await ReportsOfAsync(db, access, gone.Keys, cancellationToken)).Where(r => !removed.Contains(r)).ToList();
        if (reports.Count == 0)
            return;
        var linked = (await CourtOrderSealing.LinkedAsync(db, access, reports, cancellationToken, evenSealed: true)).ToLookup(l => l.IncidentId, l => l.RecordId);
        var on = await CourtOrderNameFieldReading.NamesOnAsync(
            db, reports.Concat(linked.SelectMany(l => l)).Distinct().ToList(), cancellationToken, filingsLeftOut: filingsGone);
        foreach (var report in reports)
        {
            var stay = linked[report].Where(r => !gone.ContainsKey(r)).Append(report).SelectMany(r => on[r]).ToHashSet();
            var people = linked[report].Distinct().Select(r => gone.GetValueOrDefault(r)).OfType<HashSet<Guid>>().Where(p => !p.Overlaps(stay)).SelectMany(p => p).ToHashSet();
            if (people.Count > 0)
                taken[(CourtOrders.IncidentRecord, report)] = [.. people, .. taken.GetValueOrDefault((CourtOrders.IncidentRecord, report)) ?? []];
        }
    }

    /// <summary>The reports that these arrests and citations are on.</summary>
    public static async Task<IReadOnlyList<Guid>> ReportsOfAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> arrestsAndCitations, CancellationToken cancellationToken) =>
        arrestsAndCitations.Count == 0
            ? []
            : (await db.IncidentArrestLinks.AsNoTracking().Where(l => arrestsAndCitations.Contains(l.ArrestId)).Select(l => l.IncidentId).ToListAsync(cancellationToken))
                .Concat(await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => arrestsAndCitations.Contains(a.Id) && a.PrimaryIncidentId != null)
                    .Select(a => a.PrimaryIncidentId!.Value).ToListAsync(cancellationToken))
                .Concat(await db.IncidentCitationLinks.AsNoTracking().Where(l => arrestsAndCitations.Contains(l.CitationId)).Select(l => l.IncidentId).ToListAsync(cancellationToken))
                .Distinct().ToList();

    /// <summary>
    /// For the check after a restore, before and after it removes: everybody on each of these reports, by the report itself or by an arrest or a citation on it.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, HashSet<Guid>>> OnReportsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> reports, CancellationToken cancellationToken)
    {
        if (reports.Count == 0)
            return new Dictionary<Guid, HashSet<Guid>>();
        var linked = (await CourtOrderSealing.LinkedAsync(db, access, reports, cancellationToken, evenSealed: true)).ToLookup(l => l.IncidentId, l => l.RecordId);
        var on = await CourtOrderNameFieldReading.NamesOnAsync(db, reports.Concat(linked.SelectMany(l => l)).Distinct().ToList(), cancellationToken);
        return reports.ToDictionary(r => r, r => linked[r].Append(r).SelectMany(x => on[x]).ToHashSet());
    }

    /// <summary>
    /// For the check after a restore, which took these people out of these records again: what a line about such a record, or about a case of it, still kept of one of them (B7)
    /// is given up, whoever its order is about, as when the later order did it (<see cref="CourtOrderRecordsRemoved.EndAsync"/>). The caller saves.
    /// </summary>
    /// <param name="removedBy">The later order: its own lines say what it did.</param>
    /// <param name="people">By record that stays, the name records that went from it.</param>
    /// <returns>Whether a line kept anything of them.</returns>
    public static async Task<bool> GiveUpNameFieldsAsync(
        IApplicationDbContext db, Guid agencyId, Guid removedBy, IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> people, CancellationToken cancellationToken)
    {
        var access = RecordAccess.AllOf(agencyId);
        var cases = await CourtOrderInvolvements.CasesOfAsync(db, access, people.Keys.ToList(), cancellationToken);
        var reportOf = await CourtOrderInvolvements.IncidentsOfAsync(db, access, cases, cancellationToken);
        var filed = (await db.CaseFilings.AsNoTracking().Where(f => cases.Contains(f.CaseId)).Select(f => new { f.CaseId, f.DefendantNameId }).ToListAsync(cancellationToken))
            .ToLookup(f => f.CaseId, f => f.DefendantNameId);
        var ids = people.Keys.Concat(cases).ToList();
        var changed = false;
        foreach (var order in await db.CourtOrders
                     .Where(o => o.AgencyId == agencyId && o.Id != removedBy && o.ScopeLines.Any(l => ids.Contains(l.RecordId) && l.NameFields.Any())).OrderBy(o => o.Id).ToListAsync(cancellationToken))
            foreach (var line in order.ScopeLines.Where(l => ids.Contains(l.RecordId)).ToList())
            {
                var names = people[reportOf.GetValueOrDefault(line.RecordId, line.RecordId)].Except(filed[line.RecordId]).ToHashSet();
                if (!line.NameFields.Any(f => names.Contains(f.NameId)))
                    continue;
                await CourtOrderRecordsRemoved.GiveUpAsync(db, order, line, names, cancellationToken);
                changed = true;
            }
        return changed;
    }

    /// <summary>
    /// A case names nobody by itself: whoever is on its report is on it. So whoever is taken off a report is off its cases as well, whether the order names a case, leaves it
    /// out or lets the agency keep it. Not off one that it leaves and that has a filing against them: that goes on naming them.
    /// </summary>
    /// <param name="taken">By record, whom the order takes out of it. The cases are added.</param>
    /// <returns>The report of each case.</returns>
    private static async Task<IReadOnlyDictionary<Guid, Guid>> WithCasesAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, IReadOnlyCollection<Guid> filingsGone,
        Dictionary<(string RecordType, Guid RecordId), HashSet<Guid>> taken, CancellationToken cancellationToken)
    {
        var reports = taken.Keys.Where(r => r.RecordType == CourtOrders.IncidentRecord).Select(r => r.RecordId).ToList();
        var cases = taken.Keys.Where(r => r.RecordType == CourtOrders.CaseRecord).Select(r => r.RecordId)
            .Concat(await CourtOrderInvolvements.CasesOfAsync(db, access, reports, cancellationToken)).Distinct().ToList();
        var reportOf = await CourtOrderInvolvements.IncidentsOfAsync(db, access, cases, cancellationToken);
        var left = order.ScopeLines.Where(l => l.Disposition == CourtOrders.Retain).Select(l => (l.RecordType, l.RecordId))
            .Concat(order.SetAsides.Select(a => (a.RecordType, a.RecordId))).Where(r => r.RecordType == CourtOrders.CaseRecord).Select(r => r.RecordId).ToHashSet();
        var filed = (await db.CaseFilings.AsNoTracking().Where(f => left.Contains(f.CaseId) && !filingsGone.Contains(f.Id)).Select(f => new { f.CaseId, f.DefendantNameId }).ToListAsync(cancellationToken))
            .ToLookup(f => f.CaseId, f => f.DefendantNameId);
        foreach (var (caseId, incidentId) in reportOf)
            if (taken.TryGetValue((CourtOrders.IncidentRecord, incidentId), out var people) && !filed[caseId].Any(people.Contains))
                taken[(CourtOrders.CaseRecord, caseId)] = [.. people, .. taken.GetValueOrDefault((CourtOrders.CaseRecord, caseId)) ?? []];
        return reportOf;
    }

    /// <summary>What a name record says of its person that a typed name is held against: its first and last names, aliases too, as they are compared, and the date of birth.</summary>
    /// <param name="Names">Each with the alias it is (<see cref="Guid.Empty"/> for the record's own name).</param>
    private sealed record KnownAs(IReadOnlyList<(Guid AliasId, (string Last, string First) Name)> Names, DateOnly? Birth)
    {
        /// <param name="left">Aliases that are left out.</param>
        public bool IsNamed(HashSet<(string Last, string First)> typed, IReadOnlySet<Guid>? left = null) =>
            Names.Any(n => typed.Contains(n.Name) && left?.Contains(n.AliasId) != true);
    }

    private static async Task<Dictionary<Guid, KnownAs>> KnownAsAsync(
        IApplicationDbContext db, RecordAccess access, List<Guid> names, CancellationToken cancellationToken)
    {
        var read = await db.Names.AsNoTracking().ReadToDecide(access).Where(n => names.Contains(n.Id))
            .Select(n => new
            {
                n.Id, n.LastOrBusinessName, n.FirstName, n.DateOfBirth,
                Aliases = n.Aliases.Where(a => a.RemovedAtUtc == null).Select(a => new { a.Id, a.LastOrBusinessName, a.FirstName }).ToList(),
            }).ToListAsync(cancellationToken);
        return read.ToDictionary(n => n.Id, n => new KnownAs(
            n.Aliases.Append(new { Id = Guid.Empty, n.LastOrBusinessName, n.FirstName })
                .Select(a => (a.Id, (MatchNormalizer.Name(a.LastOrBusinessName), MatchNormalizer.Name(a.FirstName)))).ToList(),
            n.DateOfBirth is { } born ? DateOnly.FromDateTime(born) : null));
    }

    /// <summary>
    /// Whether the caller may be told that a later order may have taken the person out of a record (PR 10c). That it asks at all says that somebody was taken out of
    /// that record, and only an order does so: it is for whoever can answer (<see cref="AnswerCourtOrderCheckCommand"/>), reads name records and is kept from no
    /// victim's name in the agency, as the lines of the later order themselves are (<see cref="CourtOrderRules.KeptSinceCarriedOutAsync"/>). Of an order that seals
    /// it is a custodian's as well (<see cref="IsAskedOf"/>). Everybody else is told nothing, not that there is something, and no count.
    /// </summary>
    public static async Task<bool> MayBeAskedAsync(IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CancellationToken cancellationToken) =>
        user.HasPermission(Permissions.CourtOrderCarryOut) && access.CanReadNames && await CourtOrderRules.SeesEveryVictimAsync(db, user, access, cancellationToken);

    /// <summary>An order that seals is found by custodians alone once it is carried out (D21). While it is open others find it, and are not told either.</summary>
    public static bool IsAskedOf(RecordAccess access, CourtOrder order) => order.Effect != CourtOrders.Seal || !access.SealedRecordsHidden;

    /// <summary>
    /// The orders that wait for somebody to say whether their person is still on a record, of those that this caller can answer for: they read every such line
    /// (<see cref="MayBeAskedAsync"/>).
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> ToCheckAsync(IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CancellationToken cancellationToken)
    {
        if (!await MayBeAskedAsync(db, user, access, cancellationToken))
            return [];
        var orders = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access)
            .Where(o => o.ScopeLines.Any(l => l.PersonGone == CourtOrders.PersonInDoubt)).ToListAsync(cancellationToken);
        var answered = new List<Guid>();
        foreach (var order in orders.Where(o => IsAskedOf(access, o)))
        {
            var readable = await CourtOrderRules.ReadableLinesAsync(db, user, access, order, cancellationToken);
            if (order.ScopeLines.Where(l => l.IsPersonInDoubt).All(l => readable.Contains(l.Id)))
                answered.Add(order.Id);
        }
        return answered;
    }
}
