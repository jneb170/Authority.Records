using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// The victims whose names only a report that the order destroys keeps from the records that stay (roadmap 1.20 PR 10d; 1.27). A pseudonym is recorded on a report and
/// goes with it, and an arrest or a field contact that was on the report, shown under it until then, would give the name to everybody who reads it.
/// </summary>
/// <remarks>
/// Asked of the records that whoever carries the order out may open, and of nothing else: a refusal for the sake of a sealed one would say that it is there (3.3
/// D21), so there the order goes ahead, and that record shows its custodians the name. Whom an arrest or a citation is of is not asked: its own screens name them
/// whatever report it is on (the owner's rulings of 6 and 7 December 2026). What was typed on any other record that stays is before the clerk (D23), who can mark it.
/// </remarks>
internal static class CourtOrderVictimNames
{
    private const string Uncovers = "This report keeps a victim's name from other records that stay.";

    /// <summary>The reports among <paramref name="lines"/> that go and would uncover a name, each with what can be done instead.</summary>
    /// <param name="texts">The texts that stay, each decided: what was marked in one is no longer in it.</param>
    public static async Task<IReadOnlyList<CourtOrderObstacle>> UncoveredAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, IReadOnlyList<CourtOrderScopeLine> lines, IReadOnlyList<CourtOrderText> texts,
        CancellationToken cancellationToken)
    {
        var goes = lines.Where(l => l.Disposition == CourtOrders.Remove).Select(l => (l.RecordType, l.RecordId)).ToHashSet();
        var reports = lines.Where(l => l is { Disposition: CourtOrders.Remove, RecordType: CourtOrders.IncidentRecord })
            .GroupBy(l => l.RecordId).ToDictionary(g => g.Key, g => g.First().Id);
        // Hardly any report protects anybody, and that is one read.
        if (reports.Count == 0 || (await PrintPseudonyms.LoadAsync(db, reports.Keys.Cast<Guid?>(), cancellationToken)).IsEmpty)
            return [];

        var staying = await StayingAsync(db, access, reports.Keys.ToList(), goes, cancellationToken);
        if (staying.Count == 0)
            return [];
        var pseudonyms = await PrintPseudonyms.LoadAsync(db, staying.SelectMany(r => r.Under).Concat(reports.Keys).Cast<Guid?>(), cancellationToken,
            asking: staying.SelectMany(r => r.People).Select(p => p.NameId));
        var said = await SaidAsync(db, order.Id, texts, cancellationToken);
        var uncovered = new Dictionary<Guid, HashSet<string>>();
        foreach (var record in staying)
        {
            // Another report that the record stays on can protect the same victim.
            var still = pseudonyms.For(record.Under.Where(id => !reports.ContainsKey(id)).Cast<Guid?>()).Victims.Select(v => v.Person).ToHashSet();
            foreach (var report in record.Under.Where(reports.ContainsKey).Distinct())
                if (Names(pseudonyms.For(report).Without(still), record, said[(record.Type, record.Id)]))
                    (uncovered.TryGetValue(report, out var types) ? types : uncovered[report] = []).Add(record.Type);
        }
        return uncovered.Select(r => new CourtOrderObstacle(reports[r.Key], Reason(!order.ReturnOnly, r.Value))).ToList();
    }

    /// <summary>A person whom a record names, by the name record or by the copy it keeps of them.</summary>
    private sealed record Named(Guid? NameId, string? AsCopied = null, DateTime? Born = null);

    /// <param name="Under">The reports whose pseudonyms it is shown under, but those that only another record which goes puts it under.</param>
    private sealed record Staying(string Type, Guid Id, IReadOnlyCollection<Guid> Under, IReadOnlyCollection<Named> People);

    private static bool Names(PseudonymSubstitution victims, Staying record, IEnumerable<string> texts) => !victims.IsNothing
        && (record.People.Any(p => victims.VictimOf(p.NameId, p.AsCopied, p.Born) is not null)
            || texts.Any(text => victims.Victims.Any(v => PseudonymSubstitution.NamesInPart(v, text))));

    /// <summary>
    /// The arrests, the citations and the field contacts that stay, were on one of <paramref name="reports"/> and can be opened by the caller. A contact is on the report
    /// of an arrest or a citation it is linked to as well, one that goes itself among them.
    /// </summary>
    private static async Task<List<Staying>> StayingAsync(
        IApplicationDbContext db, RecordAccess access, List<Guid> reports, IReadOnlySet<(string Type, Guid Id)> goes, CancellationToken cancellationToken)
    {
        var linked = (await CourtOrderSealing.LinkedAsync(db, access, reports, cancellationToken)).Select(l => (Type: l.RecordType, Id: l.RecordId)).ToHashSet();
        var staying = new List<Staying>();
        foreach (var type in new[] { CourtOrders.ArrestRecord, CourtOrders.CitationRecord })
        {
            var ids = await CourtOrderRules.ReadableIdsAsync(db, access, type, linked.Except(goes).Where(l => l.Type == type).Select(l => l.Id).ToList(), cancellationToken);
            if (ids.Count == 0)
                continue;
            var people = await CourtOrderInvolvements.ListedOnAsync(db, access, type, ids, cancellationToken);
            var byThings = (await CourtOrderDriversAndOwners.OnAsync(db, access, type, ids, cancellationToken)).ToLookup(x => x.RecordId, x => x.NameId);
            var under = type == CourtOrders.ArrestRecord
                ? await PrintPseudonyms.IncidentsOfArrestsAsync(db, ids, cancellationToken)
                : await PrintPseudonyms.IncidentsOfCitationsAsync(db, ids, cancellationToken);
            staying.AddRange(ids.Select(id => new Staying(type, id, under[id],
                [.. people[id].Select(p => new Named(p.NameId, p.Name, p.DateOfBirth)), .. byThings[id].Select(name => new Named(name))])));
        }

        var (arrests, citations) = (linked.Where(l => l.Type == CourtOrders.ArrestRecord).Select(l => l.Id).ToList(),
            linked.Where(l => l.Type == CourtOrders.CitationRecord).Select(l => l.Id).ToList());
        var contacts = await db.FieldContacts.AsNoTracking().WhereReadableDeletedOrNot(access)
            .Where(c => c.Links.Any(l => (l.RecordType == InvolvementOwnerTypes.Incident && reports.Contains(l.RecordId))
                || (l.RecordType == InvolvementOwnerTypes.Arrest && arrests.Contains(l.RecordId))
                || (l.RecordType == InvolvementOwnerTypes.Citation && citations.Contains(l.RecordId)))).ToListAsync(cancellationToken);
        // By a link that stays, or that led to a report on the order: what only a removed arrest kept from the contact is not this report's to keep.
        var underLink = await PrintPseudonyms.IncidentsOfLinksAsync(db, contacts.SelectMany(c => c.Links).Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken);
        staying.AddRange(contacts.Select(c => new Staying(CourtOrders.FieldContactRecord, c.Id,
            c.Links.SelectMany(l => underLink(l.RecordType, l.RecordId).Where(id => reports.Contains(id) || !goes.Contains((l.RecordType, l.RecordId)))).Distinct().ToList(),
            [.. c.Persons.Select(p => new Named(p.NameId,
                p.Snapshot is { } copy ? ScreenSubstitution.PrintedName(copy.FirstName, copy.MiddleName, copy.LastOrBusinessName) : null, p.Snapshot?.DateOfBirth))])));
        return staying;
    }

    /// <summary>
    /// What each arrest and each field contact will say, by the texts that somebody read (D23), without what they marked. Not a citation: its own screens show what was
    /// typed on it as it is. A file is not a text: whoever opened it saw it.
    /// </summary>
    private static async Task<ILookup<(string Type, Guid Id), string>> SaidAsync(
        IApplicationDbContext db, Guid orderId, IReadOnlyList<CourtOrderText> texts, CancellationToken cancellationToken)
    {
        var marked = (await db.CourtOrderTextReviews.AsNoTracking().Where(r => r.OrderId == orderId && r.Decision == CourtOrderTexts.Redact)
            .Select(r => new { r.Id, r.Spans }).ToListAsync(cancellationToken)).ToDictionary(r => r.Id, r => r.Spans);
        return texts.Where(t => !t.IsFile).SelectMany(t => t.Records, (t, of) => (Text: t, Of: of))
            .Where(t => t.Of.Table is "Arrests" or "FieldContacts")
            .Select(t => (Of: (t.Of.Table == "Arrests" ? CourtOrders.ArrestRecord : CourtOrders.FieldContactRecord, t.Of.Id),
                Said: marked.TryGetValue(CourtOrderTextReview.IdOf(orderId, t.Text.Store, t.Text.RowId, t.Text.Field), out var spans)
                    && CourtOrderTexts.Read(spans) is { } read ? CourtOrderTexts.Apply(t.Text.Text, read) ?? t.Text.Text : t.Text.Text))
            .ToLookup(t => t.Of, t => t.Said);
    }

    /// <summary>
    /// The report can always be kept with the person taken out of it, but under an order that allows only a return (D14), so a court's order never waits for a record it
    /// does not cover. A field contact is no record that such an order can name.
    /// </summary>
    private static string Reason(bool canKeepReport, IReadOnlySet<string> types) => (canKeepReport, types.Any(t => t != CourtOrders.FieldContactRecord)) switch
    {
        (true, true) => $"{Uncovers} Keep the report and take the person out of it, put those records on the order, or take the victim off them.",
        (true, false) => $"{Uncovers} Keep the report and take the person out of it, or take the victim off them.",
        (false, true) => $"{Uncovers} Put those records on the order, or take the victim off them.",
        (false, false) => $"{Uncovers} Take the victim off them.",
    };
}
