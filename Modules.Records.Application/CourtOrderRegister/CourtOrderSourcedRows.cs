using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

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
    Func<CourtOrderRowWords, string> Text);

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
    /// name record too, since both still say what they said.
    /// </summary>
    public static async Task<IReadOnlyList<CourtOrderSourcedRow>> ReadAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> records, CancellationToken cancellationToken)
    {
        var rows = new List<CourtOrderSourcedRow>();
        if (records.Count == 0)
            return rows;

        void Add(string kind, Guid id, Guid nameId, Guid? sourceId, DateTime recordedAtUtc, DateTime? removedAtUtc, CourtOrderSourcedValue value,
            Func<CourtOrderRowWords, string> text, params object?[] content) =>
            rows.Add(new CourtOrderSourcedRow(kind, id, nameId, sourceId!.Value, recordedAtUtc, removedAtUtc is not null, Digest([kind, id, nameId, .. content]), value, text));

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.Aliases)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.AliasTypeId, r.LastOrBusinessName, r.FirstName, r.MiddleName, r.FromDate, r.ToDate })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.Alias, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(Name: (r.LastOrBusinessName, r.FirstName, r.MiddleName), Labels: [r.AliasTypeId]),
                w => Join(GetReportPersonsHandler.DisplayName(NameTypes.Person, r.LastOrBusinessName, r.FirstName, r.MiddleName), Aside(w.Label(r.AliasTypeId)), Dates(r.FromDate, r.ToDate)),
                r.AliasTypeId, r.LastOrBusinessName, r.FirstName, r.MiddleName, r.FromDate, r.ToDate);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.AdditionalDatesOfBirth)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.DateOfBirth })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.AdditionalDateOfBirth, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(DateOfBirth: r.DateOfBirth), _ => Day(r.DateOfBirth)!, r.DateOfBirth);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.Identifiers)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.IdentifierTypeId, r.Value, r.IssuingAuthority })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.Identifier, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(Number: r.Value, Labels: [r.IdentifierTypeId]),
                w => Join(w.Label(r.IdentifierTypeId), r.Value, Aside(r.IssuingAuthority)), r.IdentifierTypeId, r.Value, r.IssuingAuthority);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.ScarsMarksTattoos)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.TypeId, r.BodyLocationId, r.Description })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.ScarMarkTattoo, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(Labels: [r.TypeId, r.BodyLocationId]),
                w => List(w.Label(r.TypeId), w.Label(r.BodyLocationId), r.Description), r.TypeId, r.BodyLocationId, r.Description);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.Addresses)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.LocationId, r.AddressTypeId, r.FromDate, r.ToDate })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.Address, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(LocationId: r.LocationId, Labels: [r.AddressTypeId]),
                w => Join(w.Locations.GetValueOrDefault(r.LocationId, "An address that is no longer in the index"), Aside(w.Label(r.AddressTypeId)), Dates(r.FromDate, r.ToDate)),
                r.LocationId, r.AddressTypeId, r.FromDate, r.ToDate);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.Emails)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.Address })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.Email, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(), _ => r.Address, r.Address);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.Employers)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.EmployerName, r.EmployerNameId, r.Occupation, r.FromDate, r.ToDate })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.Employer, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(), _ => Join(List(r.EmployerName, r.Occupation), Dates(r.FromDate, r.ToDate)),
                r.EmployerName, r.EmployerNameId, r.Occupation, r.FromDate, r.ToDate);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.OrganizationContacts)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.ContactNameId, r.RoleCode, r.Phone, r.FromDate, r.ToDate })
                     .ToListAsync(cancellationToken))
            Add(NameProfileItemKinds.OrganizationContact, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(PersonNameId: r.ContactNameId),
                w => Join(List(w.Names[r.ContactNameId].Name ?? "somebody on a deleted name record", OrganizationContactRoles.Label(r.RoleCode), r.Phone), Dates(r.FromDate, r.ToDate)),
                r.ContactNameId, r.RoleCode, r.Phone, r.FromDate, r.ToDate);

        foreach (var r in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.DescriptorHistory)
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.SubjectId, r.SourceOwnerId, r.RecordedAtUtc, r.EffectiveDate, r.HeightInches, r.WeightLbs, r.HairColorId, r.EyeColorId, r.SkinToneId })
                     .ToListAsync(cancellationToken))
            Add(CourtOrderLineRowKinds.Descriptor, r.Id, r.SubjectId, r.SourceOwnerId, r.RecordedAtUtc, null,
                new CourtOrderSourcedValue(Labels: [r.HairColorId, r.EyeColorId, r.SkinToneId]),
                w => Join(List(r.HeightInches is { } inches ? $"{inches / 12} ft {inches % 12} in" : null, r.WeightLbs is { } pounds ? $"{pounds} lb" : null,
                    After("hair", w.Label(r.HairColorId)), After("eyes", w.Label(r.EyeColorId)), After("skin", w.Label(r.SkinToneId))), Dates(r.EffectiveDate, null)),
                r.EffectiveDate, r.HeightInches, r.WeightLbs, r.HairColorId, r.EyeColorId, r.SkinToneId);

        // The jurisdiction's, like the names: a link has no rule of its own beyond the vehicle's and the person's.
        foreach (var r in await db.VehiclePersonLinks.AsNoTracking()
                     .Where(r => r.SourceOwnerId != null && records.Contains(r.SourceOwnerId.Value))
                     .Select(r => new { r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc, r.VehicleId, r.Role, r.Basis, r.FromDate, r.ToDate })
                     .ToListAsync(cancellationToken))
            Add(CourtOrderLineRowKinds.VehicleLink, r.Id, r.NameId, r.SourceOwnerId, r.RecordedAtUtc, r.RemovedAtUtc,
                new CourtOrderSourcedValue(VehicleId: r.VehicleId),
                w => Join(List(VehiclePersonRoles.Label(r.Role), w.Vehicles.GetValueOrDefault(r.VehicleId, "a vehicle that is not in the index")), Dates(r.FromDate, r.ToDate)),
                r.VehicleId, r.Role, r.Basis, r.FromDate, r.ToDate);

        return rows;
    }

    /// <summary>
    /// Of <paramref name="rows"/>, those a person decides on this line: learned from its record, and not on a name record of
    /// <paramref name="people"/>, the wrongly named person. One that somebody decided to keep or to move, and that a merge has put on such a name
    /// record since, is decided again: it would be deleted now, which nobody said.
    /// </summary>
    public static IEnumerable<CourtOrderSourcedRow> ToDecide(CourtOrderScopeLine line, IEnumerable<CourtOrderSourcedRow> rows, IReadOnlySet<Guid> people) =>
        rows.Where(r => r.SourceId == line.RecordId
            && (!people.Contains(r.NameId) || line.RowDecisions.Any(d => d.RowId == r.RowId && d.Decision != CourtOrders.DeleteRow)));

    /// <summary>
    /// What may be decided of a row: a detail goes to whoever takes the person's place only where there is one, and it is not on their name record
    /// already. An organization's contact is the organization's. What stands on the wrongly named person's own name record goes with them.
    /// </summary>
    public static IReadOnlyList<string> Allowed(CourtOrderScopeLine line, CourtOrderSourcedRow row, IReadOnlySet<Guid> people) =>
        people.Contains(row.NameId) ? [CourtOrders.DeleteRow]
        : line.SubstituteNameId is { } substitute && row.NameId != substitute && row.Kind != NameProfileItemKinds.OrganizationContact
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
        var words = await WordsAsync(db, access, rows, cancellationToken);
        var incidents = await ScreenPseudonyms.IncidentsOfAsync(db, line.RecordType, line.RecordId, cancellationToken);
        var screen = (await ScreenPseudonyms.LoadAsync(db, user, incidents, cancellationToken)).For(incidents);
        return (rows.Where(r => words.Names.ContainsKey(r.NameId)
                && (r.Value.PersonNameId is not { } person || words.Names.ContainsKey(person))
                && (r.Value.LocationId is null || access.CanReadLocations)
                && (r.Value.VehicleId is null || access.CanReadVehicles))
            .ToList(), words, screen);
    }

    /// <summary>The name records a row speaks of: the one it is on, and for an organization's contact the contact's.</summary>
    public static IEnumerable<Guid> People(CourtOrderSourcedRow row) =>
        row.Value.PersonNameId is { } person ? [row.NameId, person] : [row.NameId];

    private static async Task<CourtOrderRowWords> WordsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<CourtOrderSourcedRow> rows, CancellationToken cancellationToken)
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
        var locations = locationIds.Count == 0
            ? []
            : await db.LocationReadModels.AsNoTracking().WhereVisibleTo(access).Where(l => locationIds.Contains(l.Id))
                .Select(l => new { l.Id, l.Address, l.StreetNumber, l.StreetAddress, l.City })
                .ToDictionaryAsync(l => l.Id, l => string.IsNullOrWhiteSpace(l.Address) ? List($"{l.StreetNumber} {l.StreetAddress}", l.City) : l.Address, cancellationToken);
        var vehicleIds = rows.Select(r => r.Value.VehicleId).OfType<Guid>().Distinct().ToList();
        var vehicles = vehicleIds.Count == 0
            ? []
            : await db.VehicleReadModels.AsNoTracking().WhereVisibleTo(access).Where(v => vehicleIds.Contains(v.Id))
                .Select(v => new { v.Id, v.RecordNumber, v.ModelYear, v.MakeCode, v.Model, v.CurrentPlateNumber, v.CurrentPlateStateCode })
                .ToDictionaryAsync(v => v.Id, v => List($"vehicle {v.RecordNumber}", $"{v.ModelYear} {v.MakeCode} {v.Model}", After("plate", $"{v.CurrentPlateStateCode} {v.CurrentPlateNumber}")), cancellationToken);
        return new CourtOrderRowWords(names, labels, locations, vehicles);
    }

    // ---- Digest and words ----

    private static string Digest(IEnumerable<object?> content) => CourtOrderTexts.Digest(JsonSerializer.Serialize(content.Select(v => v switch
    {
        DateTime date => Day(date),
        null => null,
        _ => Convert.ToString(v, CultureInfo.InvariantCulture),
    })));

    private static string? Day(DateTime? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Dates(DateTime? from, DateTime? to) =>
        from is null && to is null ? null : Join(from is null ? null : $"from {Day(from)}", to is null ? null : $"to {Day(to)}");

    private static string? Aside(string? text) => string.IsNullOrWhiteSpace(text) ? null : $"({text})";

    private static string? After(string word, string? text) => string.IsNullOrWhiteSpace(text) ? null : $"{word} {text.Trim()}";

    private static string Join(params string?[] parts) => string.Join(' ', Given(parts));

    private static string List(params string?[] parts) => string.Join(", ", Given(parts));

    private static IEnumerable<string> Given(string?[] parts) => parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim());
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
