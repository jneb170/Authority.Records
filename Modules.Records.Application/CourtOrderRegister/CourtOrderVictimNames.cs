using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// The victims whose names only a record that the order destroys keeps from the records that stay (roadmap 1.20 PR 10d; 1.27). A pseudonym is recorded on a report and
/// goes with it, and an arrest or a field contact that was on the report, shown under it until then, would give the name to everybody who reads it. So does a pseudonym
/// whose entry is taken off a report that stays: whom an order is about can be a protected victim on the same report. A field contact linked to an arrest or a
/// citation alone is under the pseudonyms of that record's reports, and loses them when the record goes, though the report stays.
/// </summary>
/// <remarks>
/// Asked of every record that stays but one whose seal closes it to whoever carries the order out: a refusal for the sake of a sealed one would say that it is
/// there (3.3 D21), so there the order goes ahead, and that record shows its custodians the name. A record that is closed to them for another reason (a sensitive one,
/// one outside their scope) holds the order, which then says only that something stands in its way. Whom an arrest or a citation is of is not asked: its own screens
/// name them whatever report it is on (the owner's rulings of 6 and 7 December 2026). On an arrest only what was typed is read by the clerk (D23); a field contact
/// that nothing on the order points at is read by nobody, so its texts are read here.
/// </remarks>
internal static class CourtOrderVictimNames
{
    private const string Uncovers = "This report keeps a victim's name or details from other records that stay.";
    private const string EntryGoes = "This line takes a victim's entry off the report, which keeps their name or details from other records that stay.";

    /// <summary>The lines among <paramref name="lines"/> that would uncover a name, each with what can be done instead.</summary>
    /// <param name="texts">The texts that stay, each decided: what was marked in one is no longer in it.</param>
    /// <param name="pseudonymsGone">The pseudonyms that go with what the order deletes (<see cref="CourtOrderRemovalPlan.Pseudonyms"/>).</param>
    public static async Task<IReadOnlyList<CourtOrderObstacle>> UncoveredAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, IReadOnlyList<CourtOrderScopeLine> lines, IReadOnlyList<CourtOrderText> texts,
        IReadOnlySet<Guid> pseudonymsGone, CancellationToken cancellationToken)
    {
        var goes = lines.Where(l => l.Disposition == CourtOrders.Remove).ToDictionary(l => (l.RecordType, l.RecordId), l => l.Id);
        var reports = goes.Where(l => l.Key.RecordType == CourtOrders.IncidentRecord).ToDictionary(l => l.Key.RecordId, l => l.Value);
        var others = goes.Keys.Where(l => l.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord).ToList();
        // The reports that stay without a person's entries on them.
        var cleared = pseudonymsGone.Count == 0 ? [] : lines.Where(l => CourtOrders.TakesPersonOut(l.Disposition) && l.RecordType == CourtOrders.IncidentRecord)
            .GroupBy(l => l.RecordId).ToDictionary(g => g.Key, g => g.First().Id);
        if (reports.Count == 0 && others.Count == 0 && cleared.Count == 0)
            return [];
        // Hardly any report protects anybody, and that costs a few reads.
        var incidentsOf = await PrintPseudonyms.IncidentsOfLinksAsync(db, others, cancellationToken);
        var covering = reports.Keys.Concat(cleared.Keys).Concat(others.SelectMany(l => incidentsOf(l.RecordType, l.RecordId))).Distinct().Cast<Guid?>().ToList();
        if ((await PrintPseudonyms.LoadAsync(db, covering, cancellationToken)).IsEmpty)
            return [];

        var staying = await StayingAsync(
            db, access, [.. reports.Keys, .. cleared.Keys], reports.Keys.ToHashSet(), goes.Keys.ToHashSet(), incidentsOf, cancellationToken);
        if (staying.Count == 0)
            return [];
        var pseudonyms = await PrintPseudonyms.LoadAsync(db,
            staying.SelectMany(r => r.Under.Concat(r.Lost.SelectMany(l => l.Incidents))).Concat(reports.Keys).Distinct().Cast<Guid?>(), cancellationToken,
            asking: staying.SelectMany(r => r.People).Select(p => p.NameId));
        var said = await SaidAsync(db, order.Id, texts, cancellationToken);
        var uncovered = new Dictionary<Guid, (string Type, HashSet<(string RecordType, Guid RecordId)> Records, HashSet<(string RecordType, Guid RecordId)> Reports)>();
        foreach (var record in staying)
        {
            var under = record.Under.Distinct().ToList();
            // Another report that the record stays on can keep the same from it.
            PseudonymSubstitution[] left =
            [
                pseudonyms.For(under.Where(id => !reports.ContainsKey(id) && !cleared.ContainsKey(id)).Cast<Guid?>()),
                .. under.Where(cleared.ContainsKey).Select(id => pseudonyms.For(id).Without(Leaving(id))),
            ];
            var reviewed = said[(record.Type, record.Id)].ToList();
            var typed = reviewed.Select(t => t.Said).Concat(record.Typed.Except(reviewed.Select(t => t.Text))).ToList();
            foreach (var report in under.Where(reports.ContainsKey))
                if (Uncovered(pseudonyms.For(report), left, record, typed))
                    Held(reports[report], CourtOrders.IncidentRecord).Records.Add((record.Type, record.Id));
            foreach (var report in under.Where(cleared.ContainsKey))
                if (Uncovered(pseudonyms.For(report).Without(Remaining(report)), left, record, typed))
                    Held(cleared[report], EntryGoes).Records.Add((record.Type, record.Id));
            foreach (var lost in record.Lost)
                if (Uncovered(pseudonyms.For(lost.Incidents.Cast<Guid?>()), left, record, typed))
                {
                    var held = Held(goes[(lost.Type, lost.Id)], lost.Type);
                    held.Records.Add((record.Type, record.Id));
                    // The reason tells that these protect somebody, so it is said only to who may open them.
                    held.Reports.UnionWith(lost.Incidents.Select(id => (CourtOrders.IncidentRecord, id)));
                }
        }
        return uncovered.Select(l => new CourtOrderObstacle(l.Key, Reason(l.Value.Type, !order.ReturnOnly, l.Value.Records.Select(r => r.RecordType).ToHashSet()))
        {
            About = [.. l.Value.Records, .. l.Value.Reports],
        }).ToList();

        (string Type, HashSet<(string RecordType, Guid RecordId)> Records, HashSet<(string RecordType, Guid RecordId)> Reports) Held(Guid lineId, string type) =>
            uncovered.TryGetValue(lineId, out var held) ? held : uncovered[lineId] = (type, [], []);

        // The victims on a report that stays whose pseudonym there goes, and the others.
        HashSet<Guid> Leaving(Guid report) => pseudonyms.For(report).Victims.Where(v => v.PseudonymIds.All(pseudonymsGone.Contains)).Select(v => v.Person).ToHashSet();
        HashSet<Guid> Remaining(Guid report) => pseudonyms.For(report).Victims.Select(v => v.Person).Except(Leaving(report)).ToHashSet();
    }

    /// <summary>A person whom a record names, by the name record or by the copy it keeps of them.</summary>
    private sealed record Named(Guid? NameId, string? AsCopied = null, DateTime? Born = null, string? Address = null, string? Phone = null);

    /// <summary>An arrest or a citation that goes, and the reports that the record was under by its link to it alone.</summary>
    private sealed record Lost(string Type, Guid Id, IReadOnlyCollection<Guid> Incidents);

    /// <param name="Under">The reports whose pseudonyms it is shown under, but those that only another record which goes puts it under.</param>
    /// <param name="Typed">What is typed on it that the clerk may not have been shown.</param>
    private sealed record Staying(
        string Type, Guid Id, IReadOnlyCollection<Guid> Under, IReadOnlyCollection<Named> People,
        IReadOnlyCollection<(Guid? VehicleId, string? Plate, string? Vin)> Vehicles, IReadOnlyCollection<string> Typed, IReadOnlyCollection<Lost> Lost);

    /// <summary>
    /// Whether <paramref name="record"/> shows anything of <paramref name="victims"/> once only <paramref name="left"/> is replaced on it. Asked as the record is shown: the
    /// street in somebody's address can be called what a victim is, and stays (<see cref="PseudonymSubstitution.Address"/>).
    /// </summary>
    private static bool Uncovered(
        PseudonymSubstitution victims, IReadOnlyCollection<PseudonymSubstitution> left, Staying record, IReadOnlyCollection<string> typed)
    {
        return !victims.IsNothing
            && (record.People.Any(p => Shows(s => s.VictimOf(p.NameId, p.AsCopied, p.Born) is not null) || Shows(s => s.IsVictimPhone(p.Phone))
                    || (left.Aggregate(p.Address, (address, s) => s.AddressCell(null, address)) is { } shown && victims.AddressCell(null, shown) != shown))
                || record.Vehicles.Any(v => Shows(s => s.IsVictimVehicle(v.VehicleId, v.Plate, v.Vin)))
                || typed.Select(text => left.Aggregate(text, (rest, s) => s.Text(rest)!)).Any(text => victims.Victims.Any(v => PseudonymSubstitution.Tells(v, text))));

        bool Shows(Func<PseudonymSubstitution, bool> hides) => hides(victims) && !left.Any(hides);
    }

    /// <summary>
    /// The arrests, the citations and the field contacts that stay and are on one of <paramref name="reports"/>, or are linked to an arrest or a citation that goes,
    /// less those sealed to the caller. A contact is on the report of an arrest or a citation it is linked to as well, one that goes itself among them.
    /// </summary>
    /// <param name="removed">Those of <paramref name="reports"/> that go themselves.</param>
    private static async Task<List<Staying>> StayingAsync(
        IApplicationDbContext db, RecordAccess access, List<Guid> reports, IReadOnlySet<Guid> removed,
        IReadOnlySet<(string Type, Guid Id)> goes, Func<string, Guid, IReadOnlyList<Guid>> incidentsOfGoing, CancellationToken cancellationToken)
    {
        var linked = (await CourtOrderSealing.LinkedAsync(db, access, reports, cancellationToken)).Select(l => (Type: l.RecordType, Id: l.RecordId)).ToHashSet();
        var staying = new List<Staying>();
        foreach (var type in new[] { CourtOrders.ArrestRecord, CourtOrders.CitationRecord })
        {
            var ids = linked.Except(goes).Where(l => l.Type == type).Select(l => l.Id).ToList();
            if (ids.Count == 0)
                continue;
            var people = await CourtOrderInvolvements.ListedOnAsync(db, access, type, ids, cancellationToken);
            var byThings = (await CourtOrderDriversAndOwners.OnAsync(db, access, type, ids, cancellationToken)).ToLookup(x => x.RecordId, x => x.NameId);
            var under = type == CourtOrders.ArrestRecord
                ? await PrintPseudonyms.IncidentsOfArrestsAsync(db, ids, cancellationToken)
                : await PrintPseudonyms.IncidentsOfCitationsAsync(db, ids, cancellationToken);
            staying.AddRange(ids.Select(id => new Staying(type, id, under[id],
                [.. people[id].Select(p => new Named(p.NameId, p.Name, p.DateOfBirth)), .. byThings[id].Select(name => new Named(name))], [], [], [])));
        }

        List<Guid> Ids(string type) => linked.Concat(goes).Where(l => l.Type == type).Select(l => l.Id).Distinct().ToList();
        var (arrests, citations) = (Ids(CourtOrders.ArrestRecord), Ids(CourtOrders.CitationRecord));
        var contacts = await db.FieldContacts.AsNoTracking().ReadToDecide(access)
            .Where(c => c.Links.Any(l => (l.RecordType == InvolvementOwnerTypes.Incident && reports.Contains(l.RecordId))
                || (l.RecordType == InvolvementOwnerTypes.Arrest && arrests.Contains(l.RecordId))
                || (l.RecordType == InvolvementOwnerTypes.Citation && citations.Contains(l.RecordId)))).ToListAsync(cancellationToken);
        var sealedContacts = await CourtOrderSealing.ClosedSealsAsync(db, access, contacts.Select(c => c.Id).ToList(), cancellationToken);
        contacts.RemoveAll(c => sealedContacts.Contains(c.Id));
        // By a link that stays, or that led to a report on the order: what only a removed arrest kept from the contact is not that report's to keep.
        var underLink = await PrintPseudonyms.IncidentsOfLinksAsync(db, contacts.SelectMany(c => c.Links).Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken);
        var sealedReports = await CourtOrderSealing.ClosedSealsAsync(db, access,
            contacts.SelectMany(c => c.Links).Where(GoesItself).SelectMany(l => incidentsOfGoing(l.RecordType, l.RecordId)).Distinct().ToList(), cancellationToken);
        foreach (var c in contacts)
        {
            var under = c.Links.SelectMany(l => underLink(l.RecordType, l.RecordId).Where(id => removed.Contains(id) || !goes.Contains((l.RecordType, l.RecordId))))
                .ToHashSet();
            var lost = c.Links.Where(GoesItself)
                .Select(l => new Lost(l.RecordType, l.RecordId,
                    incidentsOfGoing(l.RecordType, l.RecordId).Where(id => !under.Contains(id) && !sealedReports.Contains(id)).ToList()))
                .Where(l => l.Incidents.Count > 0).ToList();
            staying.Add(new Staying(CourtOrders.FieldContactRecord, c.Id, under,
                [.. c.Persons.Select(p => new Named(p.NameId,
                    p.Snapshot is { } copy ? ScreenSubstitution.PrintedName(copy.FirstName, copy.MiddleName, copy.LastOrBusinessName) : null, p.Snapshot?.DateOfBirth,
                    p.Snapshot?.Address, p.Snapshot?.Phone))],
                [.. c.Vehicles.Select(v => (v.VehicleId, v.PlateNumber, v.Snapshot?.Vin))],
                // Not why its lock was taken over or why it was held, which nobody can change: an order would wait for it for ever. A hold's reason that the clerk
                // was shown is among the texts they read.
                FieldContactPseudonyms.TextsOn(c).OfType<string>().ToList(), lost));
        }
        return staying;

        // A link to an arrest or a citation that the order removes.
        bool GoesItself(FieldContactLink l) => l.RecordType != InvolvementOwnerTypes.Incident && goes.Contains((l.RecordType, l.RecordId));
    }

    /// <summary>
    /// What each arrest and each field contact will say, by the texts that somebody read (D23), without what they marked, each with what it says now. Not a citation:
    /// its own screens show what was typed on it as it is. A file is not a text: whoever opened it saw it.
    /// </summary>
    private static async Task<ILookup<(string Type, Guid Id), (string Text, string Said)>> SaidAsync(
        IApplicationDbContext db, Guid orderId, IReadOnlyList<CourtOrderText> texts, CancellationToken cancellationToken)
    {
        var marked = (await db.CourtOrderTextReviews.AsNoTracking().Where(r => r.OrderId == orderId && r.Decision == CourtOrderTexts.Redact)
            .Select(r => new { r.Id, r.Spans }).ToListAsync(cancellationToken)).ToDictionary(r => r.Id, r => r.Spans);
        return texts.Where(t => !t.IsFile).SelectMany(t => t.Records, (t, of) => (Text: t, Of: of))
            .Where(t => t.Of.Table is "Arrests" or "FieldContacts")
            .Select(t => (Of: (t.Of.Table == "Arrests" ? CourtOrders.ArrestRecord : CourtOrders.FieldContactRecord, t.Of.Id),
                t.Text.Text,
                Said: marked.TryGetValue(CourtOrderTextReview.IdOf(orderId, t.Text.Store, t.Text.RowId, t.Text.Field), out var spans)
                    && CourtOrderTexts.Read(spans) is { } read ? CourtOrderTexts.Apply(t.Text.Text, read) ?? t.Text.Text : t.Text.Text))
            .ToLookup(t => t.Of, t => (t.Text, t.Said));
    }

    /// <summary>
    /// A report can always be kept with the person taken out of it, and their entry as a victim left on it, but under an order that allows only a return (D14), so a
    /// court's order never waits for a record it does not cover. A field contact is no record that such an order can name.
    /// </summary>
    private static string Reason(string line, bool canKeepReport, IReadOnlySet<string> types)
    {
        if (line is CourtOrders.ArrestRecord or CourtOrders.CitationRecord)
            return $"This {(line == CourtOrders.ArrestRecord ? "arrest" : "citation")} keeps a victim's name or details from a field contact that stays. Take the victim off it.";
        var (says, keep) = line == EntryGoes ? (EntryGoes, "Leave that entry on the report") : (Uncovers, canKeepReport ? "Keep the report and take the person out of it" : null);
        var cover = types.Any(t => t != CourtOrders.FieldContactRecord) ? "put those records on the order" : null;
        var ways = new[] { keep, cover }.OfType<string>().ToList();
        var all = ways.Count == 0 ? "take the victim off them" : $"{string.Join(", ", ways)}, or take the victim off them";
        return $"{says} {char.ToUpperInvariant(all[0])}{all[1..]}.";
    }
}
