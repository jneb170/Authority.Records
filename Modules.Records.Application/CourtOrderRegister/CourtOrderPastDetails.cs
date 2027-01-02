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

/// <summary>Where a detail stands now: the name record it is on, the report it has its content from, and the employer or the contact that it names.</summary>
internal sealed record CourtOrderPastRow(Guid Id, Guid NameId, DateTime? RemovedAtUtc, Guid? SourceOwnerId, Guid? OtherNameId);

/// <summary>What a name record, or a detail of one, said before, learned from a record on an order (roadmap 1.29, D15).</summary>
/// <param name="Row">The detail as it is now; null for a field of the record itself.</param>
/// <param name="OtherNameId">The employer or the contact it is about, whom a merge since undone can have had it name otherwise (<see cref="IndexFactNames"/>).</param>
/// <param name="LeadsTo">Every name record it says something of: the one it was recorded on, the one its detail is on now, whom either names, and those a merge or a proposed
/// update brought it from.</param>
internal sealed record CourtOrderPastDetail(IndexFact Fact, IndexFactField Field, CourtOrderPastRow? Row, Guid? OtherNameId, IReadOnlySet<Guid> LeadsTo)
{
    /// <summary>The name record that the detail is on now: a merge, or its undoing, can have moved it since.</summary>
    public Guid NameId => Row?.NameId ?? Fact.SubjectId;

    /// <summary>The name records whose own it is beside that one, and goes with.</summary>
    public IReadOnlyList<Guid> AlsoOf => [.. new[] { Fact.SubjectId, Fact.RefersToNameId, OtherNameId }.OfType<Guid>().Distinct()];

    /// <summary>The reports that gave it, and the one that the detail has its content from now.</summary>
    public IEnumerable<Guid> Reports => new[] { Fact.SourceOwnerId, Fact.AlsoSourceOwnerId, Row?.SourceOwnerId }.OfType<Guid>();

    public bool IsFrom(Guid record) => Fact.SourceOwnerId == record || Fact.AlsoSourceOwnerId == record;

    /// <summary>A height, a weight, or a color of hair, eyes or skin.</summary>
    private bool IsDescription => Fact.ItemId is null && NameDescriptorFacts.Fields.Contains(Field);

    /// <summary>One that a report itself gave, and not a merge or somebody's edit beside it: of the report's person, whoever that is.</summary>
    public bool IsDescriptionGiven => IsDescription && Fact is { Origin: IndexFactOrigins.Report, UndoneAtUtc: null };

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
                PersonNameId: Field.Entity == typeof(NameOrganizationContact) ? OtherNameId : null,
                LocationId: Field.PlaceIn(Fact.Value));
        }
    }

    /// <summary>It in words with the field it is of, for a row of its own. A description says the day it was true: the record can show it still.</summary>
    public string Named(CourtOrderRowWords words) => IsDescription
        ? $"{Field.Label}: {CourtOrderDetailWords.Join(Text(words), CourtOrderDetailWords.On(IndexFactDate.Of(Fact).CountsFrom))}"
        : $"{Field.Label}, before: {Text(words)}";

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
            "contact" => CourtOrderDetailWords.Contact(words, OtherNameId, Part(nameof(NameOrganizationContact.RoleCode)), Part(nameof(NameOrganizationContact.Phone)), from, to),
            "height" => CourtOrderDetailWords.Height(Fact.Value),
            "weight" => $"{Fact.Value} lb",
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
    /// (1.29, D16) is that order's, and nobody else is told of it. One that nobody of the order's agency can read, since another agency's seal closes it, is not waited for, or the
    /// order could never be confirmed: it stays, closed by that seal, as what such a name record holds does (<see cref="CourtOrderNameFieldRead.IsNobodysHere"/>).
    /// </summary>
    public static async Task<IReadOnlyList<CourtOrderPastDetail>> ReadAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> records, CancellationToken cancellationToken)
    {
        // Each of the two has an index of its own.
        var said = db.IndexFacts.AsNoTracking()
            .Where(f => f.SubjectType == MasterIndexTypes.Name && f.ClosedByOrderLineId == null && (f.Value != null || f.Text != null));
        var facts = await said.Where(f => f.SourceOwnerId != null && records.Contains(f.SourceOwnerId.Value)).ToListAsync(cancellationToken);
        facts.AddRange(await said.Where(f => f.AlsoSourceOwnerId != null && records.Contains(f.AlsoSourceOwnerId.Value)).ToListAsync(cancellationToken));
        if (facts.Count == 0)
            return [];
        var fields = facts.DistinctBy(f => f.Id).OrderBy(f => f.RecordedAtUtc).ThenBy(f => f.Id)
            .Select(f => (Fact: f, Field: IndexFactCatalog.Find(f.SubjectType, f.Field))).Where(f => f.Field is not null).Select(f => (f.Fact, Field: f.Field!)).ToList();
        var rows = await RowsAsync(db, access, fields, cancellationToken);
        var meant = await NamesMeantAsync(db, fields.Select(f => f.Fact).ToList(), rows, cancellationToken);
        var brought = await BroughtFromAsync(db, fields.Select(f => f.Fact).ToList(), cancellationToken);
        var past = fields.Select(f =>
        {
            var row = f.Fact.ItemId is { } id ? rows.GetValueOrDefault(id) : null;
            var of = meant.GetValueOrDefault(f.Fact.Id);
            var leadsTo = new[] { f.Fact.SubjectId, f.Fact.RefersToNameId, of?.NameId, row?.NameId, row?.OtherNameId }.OfType<Guid>()
                .Concat(of?.NamedThen ?? new HashSet<Guid>()).Concat(brought(f.Fact)).ToHashSet();
            return new CourtOrderPastDetail(f.Fact, f.Field, row, of?.NameId ?? f.Fact.RefersToNameId, leadsTo);
        }).ToList();

        var nobodys = await NobodysHereAsync(
            db, access, past.SelectMany(p => p.Reports).Distinct().ToList(), past.SelectMany(p => p.LeadsTo).Distinct().ToList(), cancellationToken);
        return past.Where(p => !p.Reports.Concat(p.LeadsTo).Any(nobodys.Contains)).ToList();
    }

    /// <summary>
    /// Those of the reports and name records that another agency's seal closes to everybody of the order's own agency, whatever they may see. One answer, whoever reads: as they
    /// are closed to a custodian. A name is, when each record it is on is sealed by another agency or gone; a deleted record of this agency can still open it.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> NobodysHereAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> reports, IReadOnlyCollection<Guid> names, CancellationToken cancellationToken)
    {
        var (seals, agencyId) = (db.RestrictedRecords.AsNoTracking().SealsClosedTo(access, asCustodian: true, orNames: true), access.AgencyId);
        var closed = await seals.Where(id => reports.Contains(id)).ToHashSetAsync(cancellationToken);
        var on = names.Count == 0 ? []
            : await db.JuvenileOnlyNameRecords.AsNoTracking().Where(j => names.Contains(j.NameId))
                .Select(j => new { j.NameId, IsSealed = seals.Contains(j.RecordId), IsGone = j.RecordDeleted && (j.AgencyId != agencyId || j.RecordType == CourtOrders.NameRecord) })
                .ToListAsync(cancellationToken);
        closed.UnionWith(on.GroupBy(j => j.NameId).Where(g => g.Any(j => j.IsSealed) && g.All(j => j.IsSealed || j.IsGone)).Select(g => g.Key));
        return closed;
    }

    /// <summary>The detail rows as they are now, on whichever name record: removed ones, and those on a deleted one, too.</summary>
    private static async Task<IReadOnlyDictionary<Guid, CourtOrderPastRow>> RowsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<(IndexFact Fact, IndexFactField Field)> past, CancellationToken cancellationToken)
    {
        var names = new Dictionary<Guid, Guid?>();
        if (IdsOf<NameEmployer>() is { Count: > 0 } jobs)
            foreach (var job in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.Employers).Where(e => jobs.Contains(e.Id))
                         .Select(e => new { e.Id, e.EmployerNameId }).ToListAsync(cancellationToken))
                names[job.Id] = job.EmployerNameId;
        if (IdsOf<NameOrganizationContact>() is { Count: > 0 } contacts)
            foreach (var contact in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.OrganizationContacts).Where(c => contacts.Contains(c.Id))
                         .Select(c => new { c.Id, c.ContactNameId }).ToListAsync(cancellationToken))
                names[contact.Id] = contact.ContactNameId;
        var rows = new Dictionary<Guid, CourtOrderPastRow>();
        await AddAsync(n => n.Aliases);
        await AddAsync(n => n.AdditionalDatesOfBirth);
        await AddAsync(n => n.Identifiers);
        await AddAsync(n => n.ScarsMarksTattoos);
        await AddAsync(n => n.Addresses);
        await AddAsync(n => n.Emails);
        await AddAsync(n => n.Employers);
        await AddAsync(n => n.OrganizationContacts);
        return rows;

        List<Guid> IdsOf<T>() => past.Where(p => p.Field.Entity == typeof(T)).Select(p => p.Fact.ItemId).OfType<Guid>().Distinct().ToList();

        async Task AddAsync<T>(Expression<Func<Name, IEnumerable<T>>> of) where T : NameProfileItem
        {
            var ids = IdsOf<T>();
            if (ids.Count == 0)
                return;
            foreach (var row in await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(of).Where(r => ids.Contains(r.Id))
                         .Select(r => new { r.Id, r.NameId, r.RemovedAtUtc, r.SourceOwnerId }).ToListAsync(cancellationToken))
                rows[row.Id] = new CourtOrderPastRow(row.Id, row.NameId, row.RemovedAtUtc, row.SourceOwnerId, names.GetValueOrDefault(row.Id));
        }
    }

    private static async Task<IReadOnlyDictionary<Guid, IndexFactNameMeant>> NamesMeantAsync(
        IApplicationDbContext db, IReadOnlyCollection<IndexFact> facts, IReadOnlyDictionary<Guid, CourtOrderPastRow> rows, CancellationToken cancellationToken)
    {
        var now = rows.ToDictionary(r => r.Key, r => r.Value.OtherNameId);
        var naming = facts.Where(f => f.RefersToNameId is not null && f.ItemId is { } row && now.GetValueOrDefault(row) != f.RefersToNameId).Select(f => f.ItemId!.Value).Distinct().ToList();
        return naming.Count == 0
            ? new Dictionary<Guid, IndexFactNameMeant>()
            : await IndexFactNames.MeantAsync(
                db, await db.IndexFacts.AsNoTracking().Where(f => f.ItemId != null && naming.Contains(f.ItemId.Value)).ToListAsync(cancellationToken), now, cancellationToken);
    }

    /// <summary>
    /// The name records that a merge, or an update proposed for one, brought a value from: also by the undoing that marked it, since an edit beside what a merge gave can name another
    /// merge. One that is not found answers with an id that is no name record's: nobody is shown what came from who knows where.
    /// </summary>
    private static async Task<Func<IndexFact, IEnumerable<Guid>>> BroughtFromAsync(
        IApplicationDbContext db, IReadOnlyCollection<IndexFact> facts, CancellationToken cancellationToken)
    {
        var (merges, proposals) = (facts.Select(f => f.MergeId).OfType<Guid>().Distinct().ToList(), facts.Select(f => f.ProposalId).OfType<Guid>().Distinct().ToList());
        var from = new Dictionary<Guid, Guid[]>();
        if (merges.Count > 0)
            foreach (var merge in await db.NameMerges.AsNoTracking().Where(m => merges.Contains(m.Id))
                         .Select(m => new { m.Id, m.SurvivorNameId, m.RetiredNameId }).ToListAsync(cancellationToken))
                from[merge.Id] = [merge.SurvivorNameId, merge.RetiredNameId];
        if (proposals.Count > 0)
            // Another agency's too: whose it is says who may know of it, not which agency.
            using (SystemAccess.Begin())
                foreach (var proposal in await db.NameProposedUpdates.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking().Where(p => proposals.Contains(p.Id))
                             .Select(p => new { p.Id, p.NameId }).ToListAsync(cancellationToken))
                    from[proposal.Id] = [proposal.NameId];
        var undone = facts.Where(f => f.UndoneAtUtc is not null).Select(f => f.SubjectId).Distinct().ToList();
        var undoings = undone.Count == 0 ? []
            : await db.NameMerges.AsNoTracking().Where(m => undone.Contains(m.SurvivorNameId) && m.UnmergedAtUtc != null)
                .Select(m => new { m.SurvivorNameId, m.RetiredNameId, m.UnmergedAtUtc }).ToListAsync(cancellationToken);
        return fact => new[] { fact.MergeId, fact.ProposalId }.OfType<Guid>().SelectMany(id => from.GetValueOrDefault(id) ?? [id])
            .Concat(undoings.Where(m => m.SurvivorNameId == fact.SubjectId && m.UnmergedAtUtc == fact.UndoneAtUtc).Select(m => m.RetiredNameId));
    }

    /// <summary>
    /// Those of the past values in <paramref name="rows"/> that the caller may not read, by the rules of a record's history (<see cref="NameHistoryReader"/>): one that leads to a
    /// name record they may not open, or to a protected victim whose name a pseudonym keeps from them (D17); and one that another report gave as well, or has put right since, which is
    /// closed to them: the page of the name leaves its detail out whole, and so does this list.
    /// </summary>
    /// <remarks>Stricter than the history where that tells a part: here somebody else can decide it, and a count says so.</remarks>
    public static async Task<IReadOnlySet<Guid>> HiddenAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, IReadOnlyCollection<CourtOrderSourcedRow> rows, CancellationToken cancellationToken)
    {
        var past = rows.SelectMany(r => r.Past).DistinctBy(p => p.Fact.Id).ToList();
        if (past.Count == 0)
            return new HashSet<Guid>();
        var names = past.SelectMany(p => p.LeadsTo).Distinct().ToList();
        var open = !access.CanReadNames ? []
            : await db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(n => names.Contains(n.Id)).Select(n => n.Id).ToHashSetAsync(cancellationToken);
        open.ExceptWith(await ScreenPseudonyms.HiddenAmongAsync(db, user, names, cancellationToken));
        var closedReports = await AgencyScopeExtensions.ClosedSourcesAsync(access, past.SelectMany(p => p.Reports).Cast<Guid?>(), cancellationToken);
        return past.Where(p => !p.LeadsTo.All(open.Contains) || p.Reports.Any(closedReports.Contains)).Select(p => p.Fact.Id).ToHashSet();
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

    /// <param name="inches">As a fact writes it.</param>
    public static string Height(string? inches) =>
        int.TryParse(inches, NumberStyles.None, CultureInfo.InvariantCulture, out var all) ? $"{all / 12} ft {all % 12} in" : inches ?? string.Empty;

    public static string? On(DateOnly? day) => day is { } on ? $"on {on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" : null;

    public static string? Dates(string? from, string? to) =>
        from is null && to is null ? null : Join(from is null ? null : $"from {from}", to is null ? null : $"to {to}");

    public static string? Aside(string? text) => string.IsNullOrWhiteSpace(text) ? null : $"({text})";

    public static string? After(string word, string? text) => string.IsNullOrWhiteSpace(text) ? null : $"{word} {text.Trim()}";

    public static string Join(params string?[] parts) => string.Join(' ', Given(parts));

    public static string List(params string?[] parts) => string.Join(", ", Given(parts));

    private static IEnumerable<string> Given(string?[] parts) => parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim());
}
