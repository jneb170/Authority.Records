using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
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
            var typed = CourtOrderCandidateSearch.Readings(other.SubjectName).Where(r => r.First is not null)
                .Select(r => (MatchNormalizer.Name(r.Last), MatchNormalizer.Name(r.First))).ToHashSet();
            bool IsNamedSo(Guid name) => known.TryGetValue(name, out var person) && typed.Overlaps(person.Names);
            foreach (var line in other.ScopeLines.Where(l => !l.IsEndedAsRemoved && taken.ContainsKey((l.RecordType, l.RecordId))))
            {
                var gone = taken[(line.RecordType, line.RecordId)];
                bool? isTheirs;
                if (line.PersonNameId is { } person)
                    isTheirs = gone.Contains(person);
                else if (line.IsPersonOut)
                    isTheirs = false;
                // The register no longer knows the person of such an order, or never did of one that was written again from the journal. Only what was typed on the line can
                // still speak of them.
                else if (other.SubjectName.Length == 0)
                    isTheirs = line.HasTypedRetention ? null : false;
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

    /// <summary>Of each name record, the first and last names it has, aliases too, as they are compared, and the date of birth.</summary>
    private static async Task<Dictionary<Guid, (HashSet<(string Last, string First)> Names, DateOnly? Birth)>> KnownAsAsync(
        IApplicationDbContext db, RecordAccess access, List<Guid> names, CancellationToken cancellationToken) =>
        (await db.Names.AsNoTracking().ReadToDecide(access).Where(n => names.Contains(n.Id))
            .Select(n => new
            {
                n.Id, n.LastOrBusinessName, n.FirstName, n.DateOfBirth,
                Aliases = n.Aliases.Where(a => a.RemovedAtUtc == null).Select(a => new { a.LastOrBusinessName, a.FirstName }).ToList(),
            }).ToListAsync(cancellationToken))
        .ToDictionary(n => n.Id, n => (
            n.Aliases.Append(new { n.LastOrBusinessName, n.FirstName }).Select(a => (MatchNormalizer.Name(a.LastOrBusinessName), MatchNormalizer.Name(a.FirstName))).ToHashSet(),
            n.DateOfBirth is { } born ? DateOnly.FromDateTime(born) : (DateOnly?)null));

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
