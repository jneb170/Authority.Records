using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// A text that somebody typed and that the copy of a sealed record for a person who is not a criminal justice agency can print, once a custodian of records
/// answered it (roadmap 1.20 PR 7c-2; 3.3, B12 (2)).
/// </summary>
/// <param name="Store">The table of the text, with <paramref name="RowId"/> and <paramref name="Field"/> its row and column. An address of the index is one text.</param>
/// <param name="Text">As it was typed; of the place where somebody lives who is left out or withheld, its city alone.</param>
/// <param name="LineIds">The lines of the order that print it: a narrative can be on two records, and a report's description is on its case too.</param>
/// <param name="Records">The records it belongs to, by table and id.</param>
/// <param name="Plain">Of a place, where it is plainly a street or a city (<see cref="AddressLines.PlainStretches"/>); null for any other text.</param>
/// <param name="IsCityOnly">The text is a place's city, and the rest is not told.</param>
internal sealed record PrivateCopyText(
    string Store, Guid RowId, string Field, string Text, IReadOnlyList<Guid> LineIds, IReadOnlyList<(string Table, Guid Id)> Records,
    IReadOnlyList<(int Start, int End)>? Plain = null, bool IsCityOnly = false);

/// <summary>
/// What the copy of a sealed record for a person who is not a criminal justice agency is made of (roadmap 1.20 PR 7c-2; 3.3 D19, B12 (2)): who may be named on it, and
/// every typed text of the order's records with what a custodian answered. The review and the paper both come from here, so the paper prints no typed value that
/// nobody read: whatever else stands on it is a code, a date, a number of the record itself or a fixed label. A column that is not listed in
/// <see cref="TextsAsync"/> is not on the paper, and a new one stays off it until somebody puts it there.
/// </summary>
internal sealed class CourtOrderPrivateCopy
{
    private readonly CourtOrder _order;
    private readonly StateProfile _state;
    private readonly IReadOnlyDictionary<Guid, CourtOrderTextReview> _reviews;
    private readonly Dictionary<PrivateCopyText, (IReadOnlyList<ReleaseSpan> Withheld, string Digest)> _read = new(ReferenceEqualityComparer.Instance);

    private CourtOrderPrivateCopy(
        CourtOrder order, StateProfile state, CourtOrderPrivateCopyPeople people, IReadOnlyList<PrivateCopyText> texts, IReadOnlyDictionary<Guid, CourtOrderTextReview> reviews) =>
        (_order, _state, People, Texts, _reviews) = (order, state, people, texts, reviews);

    public CourtOrderPrivateCopyPeople People { get; }

    /// <summary>Every typed text of the order's records, by line and in the order the paper has them.</summary>
    public IReadOnlyList<PrivateCopyText> Texts { get; }

    /// <summary>Reads who may be named and every text with its answer, or refuses the copy (<see cref="CourtOrderPrivateCopyPeople.ReadAsync"/>).</summary>
    /// <param name="records">Of the lines whose record can still be printed (<see cref="CourtOrderPrivateCopyPeople.LinesOf"/>).</param>
    public static async Task<CourtOrderPrivateCopy> ReadAsync(
        IApplicationDbContext db, CourtOrder order, CourtOrderPrivateCopyRecords records, CourtOrderSettings settings, CancellationToken cancellationToken)
    {
        var people = await CourtOrderPrivateCopyPeople.ReadAsync(db, order, records, settings, cancellationToken);
        var texts = await TextsAsync(db, order, people, cancellationToken);
        var reviews = await db.CourtOrderTextReviews.AsNoTracking().Where(r => r.OrderId == order.Id).ToDictionaryAsync(r => r.Id, cancellationToken);
        return new CourtOrderPrivateCopy(order, settings.State, people, texts, reviews);
    }

    public Guid ItemIdOf(PrivateCopyText text) => CourtOrderTextReview.IdOf(_order.Id, text.Store, text.RowId, text.Field);

    /// <summary>The last answer there is, one that no longer holds among them.</summary>
    public CourtOrderTextReview? LastAnswerTo(PrivateCopyText text) => _reviews.GetValueOrDefault(ItemIdOf(text));

    /// <summary>
    /// What an answer holds for: the text, whom the copy is about and what was withheld in the text when it was read. Who is known to be a child, a victim or somebody
    /// else's relative comes from the records, and a record can go or change: whoever answered saw a name withheld, and it is not printed on that answer once
    /// nothing says any more that it is to be. The other way round the text is asked for again too, and what is withheld now is withheld all the same.
    /// </summary>
    public string DigestOf(PrivateCopyText text) => Read(text).Digest;

    /// <summary>What a custodian answered of the text as it is now; null while nobody has, and since it changed, or what is withheld in it.</summary>
    public CourtOrderTextReview? AnswerTo(PrivateCopyText text) =>
        LastAnswerTo(text) is { } last && CourtOrderTexts.InspectionDecisions.Contains(last.Decision) && last.Answers(_order.ScopeVersion, DigestOf(text)) ? last : null;

    /// <summary>How many texts of the line's record nobody has answered.</summary>
    public int WaitingOn(Guid lineId) => Texts.Count(t => t.LineIds.Contains(lineId) && AnswerTo(t) is null);

    /// <summary>What is kept from every such reader in the text, whatever anybody answered. Found again for each copy: a child can be on the report since.</summary>
    public IReadOnlyList<ReleaseSpan> WithheldIn(PrivateCopyText text) => Read(text).Withheld;

    private (IReadOnlyList<ReleaseSpan> Withheld, string Digest) Read(PrivateCopyText text)
    {
        if (_read.TryGetValue(text, out var read))
            return read;
        var withheld = People.Protections.WithheldIn(text.Text, _state, text.Plain);
        // The text goes last, since it can hold anything, a line that looks like one of the others too.
        var answered = new StringBuilder().Append(CultureInfo.InvariantCulture, $"{People.Subject:N}\n{withheld.Count}\n");
        foreach (var span in withheld)
            answered.Append(CultureInfo.InvariantCulture, $"{span.Start} {span.Length} {CourtOrderTexts.Digest(span.Replacement ?? string.Empty)}\n");
        return _read[text] = (withheld, CourtOrderTexts.Digest(answered.Append(text.Text).ToString()));
    }

    /// <summary>
    /// The text as the paper prints it: a victim's pseudonym, or that they are one, in brackets where their name was, and <see cref="CourtOrderTexts.Mark"/> in the
    /// place of what is withheld or was marked. Null for one that is left off, or that has nothing in it.
    /// </summary>
    /// <exception cref="DomainException"><see cref="CourtOrders.InspectionTextsCode"/> while nobody has answered it.</exception>
    public string? Printed(PrivateCopyText text)
    {
        var answer = AnswerTo(text) ?? throw Waiting();
        if (answer.Decision == CourtOrderTexts.PrintNone)
            return null;
        var marks = CourtOrderTexts.Read(answer.Spans)
            ?? throw new InvalidOperationException("What was marked in a text of an inspection order cannot be read.");
        var printed = new StringBuilder(text.Text.Length);
        var at = 0;
        foreach (var span in ReleaseSpanFinder.Merge(
                     WithheldIn(text).Concat(marks.Select(m => new ReleaseSpan(m.Start, m.Length, ReleaseReasons.Other, Replacement: null, Mandatory: false)))))
        {
            printed.Append(text.Text, at, span.Start - at).Append(span.Replacement is { } shown ? $"[{shown}]" : CourtOrderTexts.Mark);
            at = span.End;
        }
        return printed.Append(text.Text, at, text.Text.Length - at).ToString();
    }

    /// <summary>Refuses the copy of a line while nobody has answered a text of its record as it is now.</summary>
    /// <exception cref="DomainException"><see cref="CourtOrders.InspectionTextsCode"/></exception>
    public void RequireAnswered(Guid lineId)
    {
        if (WaitingOn(lineId) > 0)
            throw Waiting();
    }

    private static DomainException Waiting() => new(CourtOrders.InspectionTextsCode,
        "A text of this record has not been read for the copy, or changed since, or what is withheld in it did. Read every text and say what is printed of it first.");

    /// <summary>
    /// A short value that is typed and that no custodian is asked about, like the section of a violation or the officer on a citation: as it was typed, or null where
    /// something in it is withheld from such a reader. Not without that part, because nobody has seen how that reads.
    /// </summary>
    public string? Unread(string? value) =>
        string.IsNullOrWhiteSpace(value) || People.Protections.WithheldIn(value, _state).Count > 0 ? null : value;

    /// <summary>Where a record says it was, as the paper prints it; null for one that names no place, or whose place is left off.</summary>
    public string? PrintedPlace(Guid recordId) =>
        Texts.FirstOrDefault(t => t.Store == "Locations" && t.Records.Any(r => r.Id == recordId)) is { } place ? Printed(place) : null;

    /// <summary>What the paper prints of one typed value; null for one that was never typed, or that is left off.</summary>
    public string? Printed(string store, Guid rowId, string field) =>
        Texts.FirstOrDefault(t => t.Store == store && t.RowId == rowId && t.Field == field) is { } text ? Printed(text) : null;

    // ---- The typed texts of each kind of record ----

    private static async Task<IReadOnlyList<PrivateCopyText>> TextsAsync(
        IApplicationDbContext db, CourtOrder order, CourtOrderPrivateCopyPeople people, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var lines = CourtOrderPrivateCopyPeople.LinesOf(order).OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();
        List<Guid> Of(string recordType) => lines.Where(l => l.RecordType == recordType).Select(l => l.RecordId).ToList();
        List<Guid> arrestIds = Of(CourtOrders.ArrestRecord), citationIds = Of(CourtOrders.CitationRecord), incidentIds = Of(CourtOrders.IncidentRecord),
            caseIds = Of(CourtOrders.CaseRecord);

        var arrests = await db.Arrests.AsNoTracking().WhereVisibleTo(access).Where(a => arrestIds.Contains(a.Id))
            .Select(a => new { a.Id, a.LocationId }).ToDictionaryAsync(a => a.Id, cancellationToken);
        var citations = await db.Citations.AsNoTracking().WhereVisibleTo(access).Where(c => citationIds.Contains(c.Id))
            .Select(c => new { c.Id, c.LocationId, c.Description }).ToDictionaryAsync(c => c.Id, cancellationToken);
        var details = await db.CitationOffenseDetails.AsNoTracking().Where(d => citationIds.Contains(d.CitationId))
            .Select(d => new { d.Id, d.CitationId, d.OccurredAtText, d.NarrativeOtherViolations }).ToListAsync(cancellationToken);
        var cases = await db.Cases.AsNoTracking().Where(c => c.AgencyId == access.AgencyId && caseIds.Contains(c.Id))
            .Select(c => new { c.Id, c.IncidentId, c.DispositionReason }).ToDictionaryAsync(c => c.Id, cancellationToken);
        var reportIds = incidentIds.Concat(cases.Values.Select(c => c.IncidentId)).ToList();
        var incidents = await db.Incidents.AsNoTracking().WhereVisibleTo(access).Where(i => reportIds.Contains(i.Id))
            .Select(i => new { i.Id, i.LocationId, i.Description }).ToDictionaryAsync(i => i.Id, cancellationToken);
        var owners = arrestIds.Concat(citationIds).Concat(incidentIds).ToList();
        // The statement of an affidavit is a narrative of its arrest, and no paper but its own has it.
        var narratives = (await (
                from link in db.NarrativeLinks.AsNoTracking()
                where owners.Contains(link.OwnerId)
                join narrative in db.Narratives.AsNoTracking() on link.NarrativeId equals narrative.Id
                where !db.ArrestAffidavits.IgnoreQueryFilters(new[] { QueryFilterNames.SoftDelete }).Any(a => a.NarrativeId == narrative.Id)
                select new { link.OwnerId, link.DisplayOrder, link.LinkedAtUtc, narrative.Id, narrative.Title, narrative.Content }).ToListAsync(cancellationToken))
            .OrderBy(n => n.DisplayOrder).ThenBy(n => n.LinkedAtUtc).ThenBy(n => n.Id).ToLookup(n => n.OwnerId);
        var places = await PlacesAsync(
            db, order.JurisdictionId, people, arrests.Values.Select(a => a.LocationId).Concat(citations.Values.Select(c => c.LocationId)).Concat(incidents.Values.Select(i => i.LocationId)),
            cancellationToken);

        var texts = new Dictionary<(string Store, Guid RowId, string Field), PrivateCopyText>();
        foreach (var line in lines)
        {
            var record = (Table: CourtOrderPrivateCopyReview.TableOf(line.RecordType), Id: line.RecordId);
            switch (line.RecordType)
            {
                case CourtOrders.ArrestRecord when arrests.TryGetValue(line.RecordId, out var arrest):
                    Place(arrest.LocationId);
                    Narratives();
                    break;
                case CourtOrders.CitationRecord when citations.TryGetValue(line.RecordId, out var citation):
                    Place(citation.LocationId);
                    foreach (var typed in details.Where(d => d.CitationId == citation.Id))
                    {
                        if (TypedPlace(typed.OccurredAtText, people) is { } at)
                            Add("CitationOffenseDetails", typed.Id, "OccurredAtText", at.Text, at.Plain, at.IsCityOnly);
                        Add("CitationOffenseDetails", typed.Id, "NarrativeOtherViolations", typed.NarrativeOtherViolations);
                    }
                    Add("Citations", citation.Id, "Description", citation.Description);
                    Narratives();
                    break;
                case CourtOrders.IncidentRecord when incidents.TryGetValue(line.RecordId, out var incident):
                    Place(incident.LocationId);
                    Add("Incidents", incident.Id, "Description", incident.Description);
                    Narratives();
                    break;
                case CourtOrders.CaseRecord when cases.TryGetValue(line.RecordId, out var own) && incidents.TryGetValue(own.IncidentId, out var report):
                    // The case has no text about what happened: it is its report's.
                    Add("Incidents", report.Id, "Description", report.Description, of: ("Incidents", report.Id));
                    Add("Cases", own.Id, "DispositionReason", own.DispositionReason);
                    break;
                default:
                    throw new DomainException("court-order.scope.unreadable",
                        "A record on this order, or one linked to it, is one you cannot open, so no copy can be made of it.");
            }

            void Place(Guid? locationId)
            {
                if (places.TryGetValue(locationId ?? Guid.Empty, out var place))
                    Add("Locations", locationId!.Value, "Address", place.Text, place.Plain, place.IsCityOnly);
            }

            void Narratives()
            {
                foreach (var narrative in narratives[line.RecordId])
                {
                    Add("Narratives", narrative.Id, "Title", narrative.Title);
                    Add("Narratives", narrative.Id, "Content", narrative.Content);
                }
            }

            void Add(
                string store, Guid rowId, string field, string? text, IReadOnlyList<(int Start, int End)>? plain = null, bool isCityOnly = false,
                (string Table, Guid Id)? of = null)
            {
                if (string.IsNullOrWhiteSpace(text))
                    return;
                var key = (store, rowId, field);
                texts[key] = texts.TryGetValue(key, out var there)
                    ? there with { LineIds = [.. there.LineIds.Append(line.Id).Distinct()], Records = [.. there.Records.Append(of ?? record).Distinct()] }
                    : new PrivateCopyText(store, rowId, field, text, [line.Id], [of ?? record], plain, isCityOnly);
            }
        }
        return [.. texts.Values];
    }

    /// <summary>
    /// The places as a release copy gives them (<c>IncidentReleaseBuilder.LocationAsync</c>): the street and the city, and what a place is called only where that is all that
    /// says where it was. Where somebody lives who is left out or withheld is its city alone, or nothing.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, (string Text, IReadOnlyList<(int Start, int End)> Plain, bool IsCityOnly)>> PlacesAsync(
        IApplicationDbContext db, Guid jurisdictionId, CourtOrderPrivateCopyPeople people, IEnumerable<Guid?> locationIds, CancellationToken cancellationToken)
    {
        var ids = locationIds.OfType<Guid>().Distinct().ToList();
        var rows = await db.LocationReadModels.AsNoTracking().Where(l => ids.Contains(l.Id) && l.JurisdictionId == jurisdictionId).ToListAsync(cancellationToken);
        return (await LocationAddressFormatter.AsRecordedAsync(db, jurisdictionId, rows, cancellationToken)).ToDictionary(l => l.Id, location =>
        {
            var city = location.City?.Trim() ?? string.Empty;
            var street = location.Streets ?? LocationAddressFormatter.StreetLine(location);
            string?[] lines = location.Kind == LocationKinds.Address ? [street] : [street, LocationAddressFormatter.PlaceText(location), .. AddressLines.Of(location.Address)];
            if (lines.Any(l => people.Protections.IsProtectedAddress(location.Id, l ?? string.Empty, out _)))
                return (city, [(0, city.Length)], true);
            if (street.Length > 0)
            {
                var address = city.Length > 0 ? $"{street}, {city}" : street;
                return (address, (IReadOnlyList<(int, int)>)[(0, address.Length)], false);
            }
            var text = LocationAddressFormatter.ShortAddress(location);
            return (text, city.Length > 0 ? [(text.Length - city.Length, text.Length)] : [], false);
        });
    }

    /// <summary>A place that was typed, with the same rule.</summary>
    private static (string Text, IReadOnlyList<(int Start, int End)> Plain, bool IsCityOnly)? TypedPlace(string? typed, CourtOrderPrivateCopyPeople people)
    {
        if (string.IsNullOrWhiteSpace(typed))
            return null;
        if (!people.Protections.IsProtectedAddress(typed))
            return (typed, AddressLines.PlainStretches(typed), false);
        var city = string.Join(", ", AddressLines.Parts(typed).Where(p => p.IsCity).Select(p => typed[p.Start..p.End].Trim()));
        return city.Length > 0 ? (city, [(0, city.Length)], true) : null;
    }
}
