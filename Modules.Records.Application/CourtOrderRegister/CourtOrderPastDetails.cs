using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.History;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>What a name record, or a detail of one, said before, learned from a record on an order (roadmap 1.29, D15).</summary>
internal sealed record CourtOrderPastDetail(IndexFact Fact, IndexFactField Field)
{
    private IReadOnlyDictionary<string, string> Said => Field.PartsOf(Fact.Value, Fact.Text);

    /// <summary>What of it is compared with the wrongly named person, and what else it names.</summary>
    public CourtOrderSourcedValue Value
    {
        get
        {
            var said = Said;
            string? Part(string property) => said.GetValueOrDefault(property);
            return new CourtOrderSourcedValue(
                Name: Field.Key is "name" or "alias"
                    ? (Part(nameof(Name.LastOrBusinessName)), Part(nameof(Name.FirstName)), Part(nameof(Name.MiddleName))) : null,
                DateOfBirth: Field.Key is "birth-date" or "other-birth-date"
                    && DateTime.TryParseExact(Fact.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var born) ? born : null,
                Number: Field.Key switch
                {
                    "identifier" => Part(nameof(NameIdentifier.Value)),
                    "drivers-license" => Part(nameof(Name.DriversLicenseNumber)),
                    "ssn" or "fbi-number" or "local-number" => Fact.Value,
                    _ => null,
                },
                PersonNameId: Field.Entity == typeof(NameOrganizationContact) ? Fact.RefersToNameId : null,
                LocationId: Field.PlaceIn(Fact.Value));
        }
    }

    /// <summary>
    /// It in words, as the detail it is of is put in words: its codes and its address read as they did when it was recorded. A Social Security number is masked, as its history
    /// shows it.
    /// </summary>
    public string Text(CourtOrderRowWords words)
    {
        var (said, labels) = (Said, Field.PartsOf(Fact.Label, text: null));
        string? Part(string property) => said.GetValueOrDefault(property);
        string? Label(string property) => labels.GetValueOrDefault(property);
        string? Place(string property) => Part(property) is null ? null : words.PastPlaces.GetValueOrDefault(Fact.Id) ?? CourtOrderDetailWords.NoAddress;
        var (from, to) = (Part(nameof(NameAlias.FromDate)), Part(nameof(NameAlias.ToDate)));
        return Field.Key switch
        {
            "alias" => CourtOrderDetailWords.Alias(
                Part(nameof(NameAlias.LastOrBusinessName)), Part(nameof(NameAlias.FirstName)), Part(nameof(NameAlias.MiddleName)), Label(nameof(NameAlias.AliasTypeId)), from, to),
            "identifier" => CourtOrderDetailWords.Identifier(Label(nameof(NameIdentifier.IdentifierTypeId)), Part(nameof(NameIdentifier.Value)), Part(nameof(NameIdentifier.IssuingAuthority))),
            "address" => CourtOrderDetailWords.Address(Place(nameof(NameAddress.LocationId)), Label(nameof(NameAddress.AddressTypeId)), from, to),
            "employer" => CourtOrderDetailWords.Employer(Part(nameof(NameEmployer.EmployerName)), Part(nameof(NameEmployer.Occupation)), from, to),
            "contact" => CourtOrderDetailWords.Contact(words, Fact.RefersToNameId, Part(nameof(NameOrganizationContact.RoleCode)), Part(nameof(NameOrganizationContact.Phone)), from, to),
            _ => Field.Masked ? PrintNameReportHandler.MaskedSsn(Fact.Value) ?? string.Empty
                : CourtOrderDetailWords.List([.. Field.Parts.Select(p => p.Kind switch
                {
                    IndexFactPartKind.Place => Place(p.Property),
                    IndexFactPartKind.Picklist => Label(p.Property),
                    IndexFactPartKind.Mark => Part(p.Property) is null ? null : "yes",
                    _ => Part(p.Property),
                })]),
        };
    }
}

/// <summary>
/// The past values of name records that were learned from the records an order takes a wrongly named person off (roadmap 1.29, D15; D17 of 1.20). A detail that
/// a record gave can have another source since, and its past value then still says what that record said, perhaps of the wrongly named person.
/// </summary>
internal static class CourtOrderPastDetails
{
    /// <summary>
    /// Every such value that says something, the oldest first. One that says that a field was emptied holds nothing to decide. One that a custodian closed with a seal
    /// (1.29, D16) is that order's, and nobody else is told of it.
    /// </summary>
    public static async Task<IReadOnlyList<CourtOrderPastDetail>> ReadAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> records, CancellationToken cancellationToken)
    {
        // Each of the two has an index of its own.
        var said = db.IndexFacts.AsNoTracking()
            .Where(f => f.SubjectType == MasterIndexTypes.Name && f.ClosedByOrderLineId == null && (f.Value != null || f.Text != null));
        var facts = await said.Where(f => f.SourceOwnerId != null && records.Contains(f.SourceOwnerId.Value)).ToListAsync(cancellationToken);
        facts.AddRange(await said.Where(f => f.AlsoSourceOwnerId != null && records.Contains(f.AlsoSourceOwnerId.Value)).ToListAsync(cancellationToken));
        return facts.DistinctBy(f => f.Id).OrderBy(f => f.RecordedAtUtc).ThenBy(f => f.Id)
            .Select(f => IndexFactCatalog.Find(f.SubjectType, f.Field) is { } field ? new CourtOrderPastDetail(f, field) : null).OfType<CourtOrderPastDetail>().ToList();
    }

    /// <summary>The name record that each of these detail rows is on now, and whether it was taken off it: a merge, or its undoing, can have moved it since.</summary>
    public static async Task<IReadOnlyDictionary<Guid, (Guid NameId, bool IsRemoved)>> RowsNowAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<CourtOrderPastDetail> past, CancellationToken cancellationToken)
    {
        var rows = new Dictionary<Guid, (Guid, bool)>();
        await AddAsync(n => n.Aliases);
        await AddAsync(n => n.AdditionalDatesOfBirth);
        await AddAsync(n => n.Identifiers);
        await AddAsync(n => n.ScarsMarksTattoos);
        await AddAsync(n => n.Addresses);
        await AddAsync(n => n.Emails);
        await AddAsync(n => n.Employers);
        await AddAsync(n => n.OrganizationContacts);
        return rows;

        async Task AddAsync<T>(Expression<Func<Name, IEnumerable<T>>> of) where T : NameProfileItem
        {
            var ids = past.Where(p => p.Field.Entity == typeof(T)).Select(p => p.Fact.ItemId).OfType<Guid>().Distinct().ToList();
            if (ids.Count == 0)
                return;
            foreach (var row in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(of).Where(r => ids.Contains(r.Id))
                         .Select(r => new { r.Id, r.NameId, IsRemoved = r.RemovedAtUtc != null }).ToListAsync(cancellationToken))
                rows[row.Id] = (row.NameId, row.IsRemoved);
        }
    }

    /// <summary>
    /// Those of the past values in <paramref name="rows"/> that the caller may not read, by the rules of a record's history (<see cref="NameHistoryReader"/>): one that another
    /// report gave as well, which is closed to them; one that leads to a name record they may not open, where it was recorded, a merge brought it from, or an update was
    /// proposed for; and one that is, or names, a protected victim whose name a pseudonym keeps from them (D17).
    /// </summary>
    /// <remarks>Stricter than the history where that tells a part: here somebody else can decide it, and a count says so.</remarks>
    public static async Task<IReadOnlySet<Guid>> HiddenAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, IReadOnlyCollection<CourtOrderSourcedRow> rows, CancellationToken cancellationToken)
    {
        var facts = rows.SelectMany(r => r.Past).Select(p => p.Fact).DistinctBy(f => f.Id).ToList();
        if (facts.Count == 0)
            return new HashSet<Guid>();
        var (merges, proposals) = (facts.Select(f => f.MergeId).OfType<Guid>().Distinct().ToList(), facts.Select(f => f.ProposalId).OfType<Guid>().Distinct().ToList());
        var leadsTo = (merges.Count == 0 ? [] : await db.NameMerges.AsNoTracking().Where(m => merges.Contains(m.Id))
                .Select(m => new { m.Id, m.SurvivorNameId, m.RetiredNameId }).ToListAsync(cancellationToken))
            .SelectMany(m => new[] { (m.Id, NameId: m.SurvivorNameId), (m.Id, NameId: m.RetiredNameId) })
            .Concat((proposals.Count == 0 ? [] : await db.NameProposedUpdates.AsNoTracking().Where(p => proposals.Contains(p.Id))
                .Select(p => new { p.Id, p.NameId }).ToListAsync(cancellationToken)).Select(p => (p.Id, p.NameId)))
            .ToLookup(x => x.Id, x => x.NameId);
        List<Guid> NamesOf(IndexFact fact) =>
            [fact.SubjectId, .. new[] { fact.RefersToNameId }.OfType<Guid>(), .. new[] { fact.MergeId, fact.ProposalId }.OfType<Guid>().SelectMany(id => leadsTo[id])];

        var names = facts.SelectMany(NamesOf).Concat(rows.Where(r => r.Past.Count > 0).Select(r => r.NameId)).Distinct().ToList();
        var open = !access.CanReadNames ? []
            : await db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(n => names.Contains(n.Id)).Select(n => n.Id).ToHashSetAsync(cancellationToken);
        var withheld = await ScreenPseudonyms.HiddenAmongAsync(db, user, names, cancellationToken);
        var closedReports = await AgencyScopeExtensions.ClosedSourcesAsync(
            access, facts.SelectMany(f => new[] { f.SourceOwnerId, f.AlsoSourceOwnerId }), cancellationToken);
        return rows.SelectMany(r => r.Past.Select(p => (r.NameId, p.Fact)))
            .Where(x => NamesOf(x.Fact).Append(x.NameId).Any(id => !open.Contains(id) || withheld.Contains(id))
                        || (x.Fact.SourceOwnerId is { } report && closedReports.Contains(report))
                        || (x.Fact.AlsoSourceOwnerId is { } other && closedReports.Contains(other)))
            .Select(x => x.Fact.Id).ToHashSet();
    }

    /// <summary>How the address in each of these reads for the caller: the words kept with it are the location's own, which can say who lives there.</summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> PlacesAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, IReadOnlyCollection<CourtOrderPastDetail> past, CancellationToken cancellationToken)
    {
        var copied = past.Select(p => (p.Fact.Id, Place: p.Field.PlaceIn(p.Fact.Value), Words: p.Field.PlaceLabelIn(p.Fact.Label)))
            .Where(p => p.Place is not null && p.Words is not null)
            .DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => new CopiedAddress(NameId: null, p.Place, p.Words));
        if (copied.Count == 0 || !access.CanReadLocations)
            return new Dictionary<Guid, string>();
        var words = await ScreenPseudonyms.ForCopiedAddressesAsync(db, user, copied.Values, cancellationToken);
        return copied.Select(c => (c.Key, Text: words.Address(c.Value))).Where(c => !string.IsNullOrWhiteSpace(c.Text)).ToDictionary(c => c.Key, c => c.Text!);
    }
}

/// <summary>How each kind of detail is put in words, for a clerk who decides whose it is: the one a name record has now, and what it was before.</summary>
internal static class CourtOrderDetailWords
{
    public const string NoAddress = "An address that is no longer in the index";

    public static string Alias(string? last, string? first, string? middle, string? type, string? from, string? to) =>
        Join(GetReportPersonsHandler.DisplayName(NameTypes.Person, last ?? string.Empty, first, middle), Aside(type), Dates(from, to));

    public static string Identifier(string? type, string? number, string? issuer) => Join(type, number, Aside(issuer));

    public static string Address(string? address, string? type, string? from, string? to) => Join(address ?? NoAddress, Aside(type), Dates(from, to));

    public static string Employer(string? employer, string? occupation, string? from, string? to) => Join(List(employer, occupation), Dates(from, to));

    /// <param name="person">One whose name record the reader may open (<see cref="CourtOrderSourcedRows.ShownAsync"/>).</param>
    public static string Contact(CourtOrderRowWords words, Guid? person, string? role, string? phone, string? from, string? to) =>
        Join(List(person is { } id ? words.Names[id].Name ?? "somebody on a deleted name record" : null, role is null ? null : OrganizationContactRoles.Label(role), phone), Dates(from, to));

    public static string? Dates(string? from, string? to) =>
        from is null && to is null ? null : Join(from is null ? null : $"from {from}", to is null ? null : $"to {to}");

    public static string? Aside(string? text) => string.IsNullOrWhiteSpace(text) ? null : $"({text})";

    public static string? After(string word, string? text) => string.IsNullOrWhiteSpace(text) ? null : $"{word} {text.Trim()}";

    public static string Join(params string?[] parts) => string.Join(' ', Given(parts));

    public static string List(params string?[] parts) => string.Join(", ", Given(parts));

    private static IEnumerable<string> Given(string?[] parts) => parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim());
}
