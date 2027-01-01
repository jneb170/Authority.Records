using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.History;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;
using static Modules.Records.Application.CourtOrderRegister.CourtOrderDetailWords;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// One detail of a name record, or one link of a person to a vehicle, that was learned from a record on an order (D17). Its content is read
/// whoever may see it, so that it can be counted and compared; it is shown only through <see cref="CourtOrderSourcedRows.ShownAsync"/>.
/// </summary>
/// <param name="Kind">One of <see cref="CourtOrderLineRowKinds.All"/>.</param>
/// <param name="SourceId">The arrest, the citation or the report it was learned from.</param>
/// <param name="Digest">Which content was read, and on whose name record it stood: one that was edited, or moved by a merge, has another.</param>
/// <param name="Text">The detail in words, from what it points at.</param>
internal sealed record CourtOrderSourcedRow(
    string Kind, Guid RowId, Guid NameId, Guid SourceId, DateTime RecordedAtUtc, bool IsRemoved, string Digest, CourtOrderSourcedValue Value,
    Func<CourtOrderRowWords, string> Text)
{
    /// <summary>
    /// What a detail said before that the same record gave (roadmap 1.29): it is read with the detail, and stays or goes with it. Of a past value that is decided by
    /// itself, that one.
    /// </summary>
    public IReadOnlyList<CourtOrderPastDetail> Past { get; init; } = [];

    /// <summary>The name records that a past value is of beside <see cref="NameId"/>: the one it was recorded on, and the one it refers to. It goes with the person on any of them.</summary>
    public IReadOnlyList<Guid> AlsoOf { get; init; } = [];

    public bool IsOf(IReadOnlySet<Guid> people) => people.Contains(NameId) || AlsoOf.Any(people.Contains);
}

/// <summary>What of a detail is compared with the wrongly named person, and what else it names.</summary>
internal sealed record CourtOrderSourcedValue(
    (string? Last, string? First, string? Middle)? Name = null, DateTime? DateOfBirth = null, string? Number = null, Guid? PersonNameId = null,
    Guid? LocationId = null, Guid? VehicleId = null, IReadOnlyList<Guid?>? Labels = null);

/// <summary>What the details point at, as the reader sees it.</summary>
/// <param name="Names">The name records the reader may open; of a deleted one without its number and name, for a reader who may not see deleted names (1.3, D30).</param>
internal sealed record CourtOrderRowWords(
    IReadOnlyDictionary<Guid, CourtOrderRowName> Names, IReadOnlyDictionary<Guid, string> Labels,
    IReadOnlyDictionary<Guid, string> Locations, IReadOnlyDictionary<Guid, string> Vehicles)
{
    public string? Label(Guid? id) => id is { } x ? Labels.GetValueOrDefault(x) : null;

    /// <summary>The address in a past value, by the value's id, as it read when it was recorded.</summary>
    public IReadOnlyDictionary<Guid, string> PastPlaces { get; init; } = new Dictionary<Guid, string>();
}

internal sealed record CourtOrderRowName(long? Number, string? Name, bool IsDeleted);

/// <summary>
/// The details learned from the records an order takes a wrongly named person off (D17). On that person's own name records they go with the order;
/// on anybody else's each is decided by a person, since it can be about either of them.
/// </summary>
internal static class CourtOrderSourcedRows
{
    /// <summary>
    /// Every such row whose source is one of <paramref name="records"/>, on whichever name record: those that were removed and those on a deleted
    /// name record too, since both still say what they said. And what a name record said before, learned from one of them (roadmap 1.29): with the detail where
    /// that has the same source still, and by itself where it has another one, or none, since.
    /// </summary>
    /// <param name="people">By the record, every name record of the wrongly named person, whose own past values are not read with somebody else's detail: they go.</param>
    public static async Task<IReadOnlyList<CourtOrderSourcedRow>> ReadAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> people, CancellationToken cancellationToken)
    {
        var rows = new List<CourtOrderSourcedRow>();
        if (people.Count == 0)
            return rows;
        var records = people.Keys.ToList();
        var past = await CourtOrderPastDetails.ReadAsync(db, records, cancellationToken);
        var pastOf = past.Where(p => p.Fact.ItemId is not null).ToLookup(p => p.Fact.ItemId!.Value);

        void Add(string kind, object said, Guid id, Guid nameId, Guid? sourceId, DateTime recordedAtUtc, DateTime? removedAtUtc, CourtOrderSourcedValue value,
            Func<CourtOrderRowWords, string> text, params object?[] content)
        {
            // Only what the detail does not say still, each once.
            var before = pastOf[id].Where(p => IsFrom(p.Fact, sourceId!.Value) && !AlsoOf(p.Fact).Any(people[sourceId.Value].Contains) && !IsSaidBy(said, p))
                .DistinctBy(p => (p.Fact.Field, p.Fact.Value, p.Fact.Text)).ToList();
            rows.Add(new CourtOrderSourcedRow(kind, id, nameId, sourceId!.Value, recordedAtUtc, removedAtUtc is not null,
                Digest([kind, id, nameId, .. content, .. before.SelectMany(p => new object?[] { p.Fact.Field, p.Fact.Value ?? p.Fact.Text })]), value,
                before.Count == 0 ? text : w => $"{text(w)} (before: {string.Join("; ", before.Select(p => p.Text(w)))})") { Past = before });
        }

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.Aliases)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.AliasTypeId, r.LastOrBusinessName, r.FirstName, r.MiddleName, r.FromDate, r.ToDate })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.Alias, r, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(Name: (r.LastOrBusinessName, r.FirstName, r.MiddleName), Labels: [r.AliasTypeId]),
                w => CourtOrderDetailWords.Alias(r.LastOrBusinessName, r.FirstName, r.MiddleName, w.Label(r.AliasTypeId), Day(r.FromDate), Day(r.ToDate)),
                r.AliasTypeId, r.LastOrBusinessName, r.FirstName, r.MiddleName, r.FromDate, r.ToDate);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.AdditionalDatesOfBirth)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.DateOfBirth })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.AdditionalDateOfBirth, r, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(DateOfBirth: r.DateOfBirth), _ => Day(r.DateOfBirth)!, r.DateOfBirth);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.Identifiers)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.IdentifierTypeId, r.Value, r.IssuingAuthority })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.Identifier, r, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(Number: r.Value, Labels: [r.IdentifierTypeId]),
                w => CourtOrderDetailWords.Identifier(w.Label(r.IdentifierTypeId), r.Value, r.IssuingAuthority), r.IdentifierTypeId, r.Value, r.IssuingAuthority);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.ScarsMarksTattoos)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.TypeId, r.BodyLocationId, r.Description })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.ScarMarkTattoo, r, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(Labels: [r.TypeId, r.BodyLocationId]),
                w => List(w.Label(r.TypeId), w.Label(r.BodyLocationId), r.Description), r.TypeId, r.BodyLocationId, r.Description);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.Addresses)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.LocationId, r.AddressTypeId, r.FromDate, r.ToDate })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.Address, r, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(LocationId: r.LocationId, Labels: [r.AddressTypeId]),
                w => CourtOrderDetailWords.Address(w.Locations.GetValueOrDefault(r.LocationId), w.Label(r.AddressTypeId), Day(r.FromDate), Day(r.ToDate)),
                r.LocationId, r.AddressTypeId, r.FromDate, r.ToDate);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.Emails)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.Address })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.Email, r, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(), _ => r.Address, r.Address);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.Employers)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.EmployerName, r.EmployerNameId, r.Occupation, r.FromDate, r.ToDate })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.Employer, r, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(), _ => CourtOrderDetailWords.Employer(r.EmployerName, r.Occupation, Day(r.FromDate), Day(r.ToDate)),
                r.EmployerName, r.EmployerNameId, r.Occupation, r.FromDate, r.ToDate);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.OrganizationContacts)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.ContactNameId, r.RoleCode, r.Phone, r.FromDate, r.ToDate })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.OrganizationContact, r, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(PersonNameId: r.ContactNameId),
                w => CourtOrderDetailWords.Contact(w, r.ContactNameId, r.RoleCode, r.Phone, Day(r.FromDate), Day(r.ToDate)),
                r.ContactNameId, r.RoleCode, r.Phone, r.FromDate, r.ToDate);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.DescriptorHistory)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.SubjectId, r.SourceOwnerId, r.RecordedAtUtc, r.EffectiveDate, r.HeightInches, r.WeightLbs, r.HairColorId, r.EyeColorId, r.SkinToneId })
                     .ToListAsync(cancellationToken))
            Add(CourtOrderLineRowKinds.Descriptor, r, r.Id, r.SubjectId, r.SourceOwnerId, r.RecordedAtUtc, null,
                new CourtOrderSourcedValue(Labels: [r.HairColorId, r.EyeColorId, r.SkinToneId]),
                w => Join(List(r.HeightInches is { } inches ? $"{inches / 12} ft {inches % 12} in" : null, r.WeightLbs is { } pounds ? $"{pounds} lb" : null,
                    After("hair", w.Label(r.HairColorId)), After("eyes", w.Label(r.EyeColorId)), After("skin", w.Label(r.SkinToneId))), Dates(Day(r.EffectiveDate), null)),
                r.EffectiveDate, r.HeightInches, r.WeightLbs, r.HairColorId, r.EyeColorId, r.SkinToneId);

        // The jurisdiction's, like the names: a link has no rule of its own beyond the vehicle's and the person's.
        foreach (var r in await db.VehiclePersonLinks.AsNoTracking()
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.VehicleId, r.Role, r.Basis, r.FromDate, r.ToDate })
                     .ToListAsync(cancellationToken))
            Add(CourtOrderLineRowKinds.VehicleLink, r, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(VehicleId: r.VehicleId),
                w => Join(List(VehiclePersonRoles.Label(r.Role), w.Vehicles.GetValueOrDefault(r.VehicleId, "a vehicle that is not in the index")), Dates(Day(r.FromDate), Day(r.ToDate))),
                r.VehicleId, r.Role, r.Basis, r.FromDate, r.ToDate);

        // What a record gave that no detail on its list still holds: each by itself, on the name record its detail is on now.
        var sourceOf = rows.ToLookup(r => r.RowId, r => r.SourceId);
        var alone = past.SelectMany(p => records.Where(record => IsFrom(p.Fact, record) && (p.Fact.ItemId is not { } row || !sourceOf[row].Contains(record) || IsTheirs(p.Fact, record)))
            .Select(record => (Past: p, Record: record))).ToList();
        var now = await CourtOrderPastDetails.RowsNowAsync(db, access, alone.Select(a => a.Past).ToList(), cancellationToken);
        foreach (var (p, record) in alone)
        {
            var (fact, kind) = (p.Fact, CourtOrderLineRowKinds.PastValue);
            var on = fact.ItemId is { } row && now.TryGetValue(row, out var found) ? found : (NameId: fact.SubjectId, IsRemoved: false);
            rows.Add(new CourtOrderSourcedRow(kind, fact.Id, on.NameId, record, fact.RecordedAtUtc, on.IsRemoved,
                Digest([kind, fact.Id, on.NameId, fact.Value ?? fact.Text]), p.Value, w => $"{p.Field.Label}, before: {p.Text(w)}") { Past = [p], AlsoOf = AlsoOf(fact) });
        }
        return rows;

        bool IsTheirs(IndexFact fact, Guid record) => AlsoOf(fact).Any(people[record].Contains);
    }

    /// <summary>By the record of each of <paramref name="lines"/>, the name records of the wrongly named person on it.</summary>
    /// <param name="people">Every name record of the person that a line names by one of them.</param>
    public static IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> PeopleOn(IEnumerable<CourtOrderScopeLine> lines, Func<Guid, IEnumerable<Guid>> people) =>
        lines.GroupBy(l => l.RecordId).ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.SelectMany(l => people(l.PersonNameId!.Value)).ToHashSet());

    private static bool IsFrom(IndexFact fact, Guid record) => fact.SourceOwnerId == record || fact.AlsoSourceOwnerId == record;

    private static IReadOnlyList<Guid> AlsoOf(IndexFact fact) => fact.RefersToNameId is { } other ? [fact.SubjectId, other] : [fact.SubjectId];

    /// <summary>Whether the detail still says it.</summary>
    /// <param name="said">What was read of the detail, each column by the name of its property.</param>
    private static bool IsSaidBy(object said, CourtOrderPastDetail past)
    {
        var now = past.Field.ValueOf(property => IndexFactField.Read(said, property));
        return now.Value == past.Fact.Value && now.Text == past.Fact.Text;
    }

    /// <summary>
    /// Of <paramref name="rows"/>, those a person decides on this line: learned from its record, and not on a name record of
    /// <paramref name="people"/>, the wrongly named person. One that somebody decided to keep or to move, and that a merge has put on such a name
    /// record since, is decided again: it would be deleted now, which nobody said.
    /// </summary>
    public static IEnumerable<CourtOrderSourcedRow> ToDecide(CourtOrderScopeLine line, IEnumerable<CourtOrderSourcedRow> rows, IReadOnlySet<Guid> people) =>
        rows.Where(r => r.SourceId == line.RecordId
            && (!r.IsOf(people) || line.RowDecisions.Any(d => d.RowId == r.RowId && d.Decision != CourtOrders.DeleteRow)));

    /// <summary>
    /// What may be decided of a row: a detail goes to whoever takes the person's place only where there is one, and it is not on their name record
    /// already. An organization's contact is the organization's, and what a record said before is that record's: nobody else's history says it. What stands on the wrongly named person's own name record goes with them.
    /// </summary>
    public static IReadOnlyList<string> Allowed(CourtOrderScopeLine line, CourtOrderSourcedRow row, IReadOnlySet<Guid> people) =>
        row.IsOf(people) ? [CourtOrders.DeleteRow]
        : line.SubstituteNameId is { } substitute && row.NameId != substitute
          && row.Kind is not (NameProfileItemKinds.OrganizationContact or CourtOrderLineRowKinds.PastValue)
            ? CourtOrders.RowDecisions
            : [CourtOrders.KeepRow, CourtOrders.DeleteRow];

    /// <summary>The decision that holds for the row as it is now, or null: one made about another content, or before it was moved to another name record, does not.</summary>
    public static string? DecisionOn(CourtOrderScopeLine line, CourtOrderSourcedRow row, IReadOnlySet<Guid> people) =>
        line.RowDecisions.FirstOrDefault(d => d.RowId == row.RowId) is { } decision && decision.Digest == row.Digest
            && Allowed(line, row, people).Contains(decision.Decision)
            ? decision.Decision
            : null;

    /// <summary>
    /// Of <paramref name="rows"/>, those the caller may read, with the words for them: the name record each is on and whatever it points at are ones they could
    /// open. What points at an address or a vehicle that is no longer in the index says so, and is theirs to decide: nobody can read more of it.
    /// </summary>
    /// <remarks>
    /// Only for a line the caller may read. One on a report, or its arrest, with a victim whose name a pseudonym keeps from them is not
    /// (<see cref="CourtOrderInvolvements.WithheldAsync"/>), so no detail here is that of a victim on the record's own reports; the screen says which of
    /// those victims' true names were shown. A pseudonym on another report says nothing of the name record here, as on that name record's own page.
    /// </remarks>
    public static async Task<(IReadOnlyList<CourtOrderSourcedRow> Rows, CourtOrderRowWords Words, ScreenSubstitution Screen)> ShownAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrderScopeLine line, IReadOnlyList<CourtOrderSourcedRow> rows,
        CancellationToken cancellationToken)
    {
        var words = await WordsAsync(db, user, access, rows, cancellationToken);
        var hidden = await CourtOrderPastDetails.HiddenAsync(db, user, access, rows, cancellationToken);
        var incidents = await ScreenPseudonyms.IncidentsOfAsync(db, line.RecordType, line.RecordId, cancellationToken);
        var screen = (await ScreenPseudonyms.LoadAsync(db, user, incidents, cancellationToken, asking: rows.SelectMany(People).Cast<Guid?>())).For(incidents);
        return (rows.Where(r => People(r).All(words.Names.ContainsKey)
                && !r.Past.Any(p => hidden.Contains(p.Fact.Id))
                && (access.CanReadLocations || (r.Value.LocationId is null && r.Past.All(p => p.Value.LocationId is null)))
                && (r.Value.VehicleId is null || access.CanReadVehicles))
            .ToList(), words, screen);
    }

    /// <summary>The name records a row speaks of: the one it is on, and for an organization's contact the contact's, now and before.</summary>
    public static IEnumerable<Guid> People(CourtOrderSourcedRow row) =>
        new[] { row.NameId, row.Value.PersonNameId }.Concat(row.Past.Select(p => p.Value.PersonNameId)).OfType<Guid>().Distinct();

    private static async Task<CourtOrderRowWords> WordsAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, IReadOnlyList<CourtOrderSourcedRow> rows, CancellationToken cancellationToken)
    {
        var nameIds = rows.SelectMany(People).Distinct().ToList();
        var names = nameIds.Count == 0 || !access.CanReadNames
            ? new Dictionary<Guid, CourtOrderRowName>()
            : await db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(n => nameIds.Contains(n.Id))
                .Select(n => new { n.Id, n.RecordNumber, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.IsDeleted })
                .ToDictionaryAsync(n => n.Id, n => n.IsDeleted && !access.CanSeeDeletedNames
                    ? new CourtOrderRowName(null, null, true)
                    : new CourtOrderRowName(n.RecordNumber, GetReportPersonsHandler.DisplayName(n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName), n.IsDeleted),
                    cancellationToken);
        var labelIds = rows.SelectMany(r => r.Value.Labels ?? []).OfType<Guid>().Distinct().ToList();
        var labels = labelIds.Count == 0
            ? []
            : await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(p => labelIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);
        var locationIds = rows.Select(r => r.Value.LocationId).OfType<Guid>().Distinct().ToList();
        // As the location's page shows them: a name the place has for a protected person is left out for whoever may not see it.
        var places = locationIds.Count == 0
            ? []
            : await db.LocationReadModels.AsNoTracking().WhereVisibleTo(access).Where(l => locationIds.Contains(l.Id)).ToListAsync(cancellationToken);
        var placeWords = await ScreenPseudonyms.ForPlacesAsync(db, user, places, cancellationToken);
        var locations = places.ToDictionary(l => l.Id, l => LocationAddressText.Format(l, placeWords) ?? string.Empty);
        var vehicleIds = rows.Select(r => r.Value.VehicleId).OfType<Guid>().Distinct().ToList();
        var vehicles = vehicleIds.Count == 0
            ? []
            : await db.VehicleReadModels.AsNoTracking().WhereVisibleTo(access).Where(v => vehicleIds.Contains(v.Id))
                .Select(v => new { v.Id, v.RecordNumber, v.ModelYear, v.MakeCode, v.Model, v.CurrentPlateNumber, v.CurrentPlateStateCode })
                .ToDictionaryAsync(v => v.Id, v => List($"vehicle {v.RecordNumber}", $"{v.ModelYear} {v.MakeCode} {v.Model}", After("plate", $"{v.CurrentPlateStateCode} {v.CurrentPlateNumber}")), cancellationToken);
        return new CourtOrderRowWords(names, labels, locations, vehicles)
        {
            PastPlaces = await CourtOrderPastDetails.PlacesAsync(db, user, access, rows.SelectMany(r => r.Past).ToList(), cancellationToken),
        };
    }

    // ---- Digest and words ----

    private static string Digest(IEnumerable<object?> content) => CourtOrderTexts.Digest(JsonSerializer.Serialize(content.Select(v => v switch
    {
        DateTime date => Day(date),
        null => null,
        _ => Convert.ToString(v, CultureInfo.InvariantCulture),
    })));

    private static string? Day(DateTime? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// What the wrongly named person is called and known by, on the name records of theirs that the caller can open and in the order: a detail
/// on somebody else's name record that repeats it is suggested for deletion (D17). What was learned from the record itself is left out, since that can be
/// the one arrested's. A person decides every row all the same.
/// </summary>
/// <remarks>Once the numbers are protected (roadmap 1.6 PR 3), they are compared through that convention and never as clear columns (amendment A7).</remarks>
internal sealed class CourtOrderPersonDetails
{
    private readonly List<(IReadOnlySet<string> All, IReadOnlySet<string> LastAndFirst)> _names = [];
    private readonly HashSet<DateTime> _births = [];
    private readonly HashSet<string> _numbers = new(StringComparer.Ordinal);
    private readonly IReadOnlySet<Guid> _people;

    private CourtOrderPersonDetails(IReadOnlySet<Guid> people) => _people = people;

    public static async Task<CourtOrderPersonDetails> ReadAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, Guid recordId, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        var details = new CourtOrderPersonDetails(people);
        details._names.Add((Words(order.SubjectName), new HashSet<string>()));
        details.AddBirth(order.SubjectDateOfBirth?.ToDateTime(TimeOnly.MinValue));
        if (!access.CanReadNames)
            return details;
        foreach (var n in await db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(n => people.Contains(n.Id))
                     .Select(n => new
                     {
                         n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth, n.DriversLicenseNumber, n.SocialSecurityNumber, n.FbiNumber, n.LocalNumber,
                         Aliases = n.Aliases.Where(r => r.RemovedAtUtc == null && r.SourceOwnerId != recordId)
                             .Select(r => new { r.LastOrBusinessName, r.FirstName, r.MiddleName }).ToList(),
                         Births = n.AdditionalDatesOfBirth.Where(r => r.RemovedAtUtc == null && r.SourceOwnerId != recordId).Select(r => r.DateOfBirth).ToList(),
                         Numbers = n.Identifiers.Where(r => r.RemovedAtUtc == null && r.SourceOwnerId != recordId).Select(r => r.Value).ToList(),
                     }).ToListAsync(cancellationToken))
        {
            details.AddName(n.LastOrBusinessName, n.FirstName, n.MiddleName);
            foreach (var alias in n.Aliases)
                details.AddName(alias.LastOrBusinessName, alias.FirstName, alias.MiddleName);
            details.AddBirth(n.DateOfBirth);
            foreach (var birth in n.Births)
                details.AddBirth(birth);
            foreach (var number in n.Numbers.Concat([n.DriversLicenseNumber, n.SocialSecurityNumber, n.FbiNumber, n.LocalNumber]))
                details.AddNumber(number);
        }
        return details;
    }

    /// <summary>Whether the detail says the person's name, a date of birth or a number of theirs, or names them as a contact.</summary>
    public bool AreIn(CourtOrderSourcedValue value) =>
        (value.Name is { } name && IsNamed(Words(name.Last, name.First, name.Middle)))
        || (value.DateOfBirth is { } birth && _births.Contains(birth.Date))
        || (value.Number is { } number && MatchNormalizer.Identifier(number) is { Length: > 0 } same && _numbers.Contains(same))
        || (value.PersonNameId is { } person && _people.Contains(person));

    /// <summary>Two words of a name at least, all of them theirs, or both their last and their first among them: a relative shares the last name.</summary>
    private bool IsNamed(IReadOnlySet<string> words) => words.Count >= 2
        && _names.Any(n => words.IsSubsetOf(n.All) || (n.LastAndFirst.Count >= 2 && n.LastAndFirst.IsSubsetOf(words)));

    private void AddName(string? last, string? first, string? middle) => _names.Add((Words(last, first, middle), Words(last, first)));

    private void AddBirth(DateTime? birth)
    {
        if (birth is { } date)
            _births.Add(date.Date);
    }

    private void AddNumber(string? number)
    {
        if (MatchNormalizer.Identifier(number) is { Length: > 0 } same)
            _numbers.Add(same);
    }

    private static IReadOnlySet<string> Words(params string?[] parts) => parts.Select(MatchNormalizer.NameForms)
        .SelectMany(f => f.Skip(f.Count > 1 ? 1 : 0)).Where(w => w.Length > 1).ToHashSet(StringComparer.Ordinal);
}
