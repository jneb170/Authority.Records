using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <summary>A person's description as it stood from a day on, as one reader may see it.</summary>
/// <param name="Id">The fact of the first value that was recorded then; the name's own id for what it said when it was made.</param>
/// <param name="Values">All five: what was not recorded then is as it was before.</param>
/// <param name="RecordedByUserId">Empty where nobody is known.</param>
/// <param name="Source">The report it came from. Whoever shows this asks first whether that report may be named.</param>
public sealed record NameDescription(
    Guid Id, DateOnly Day, bool IsCurrent, NameDescriptors Values, DateTime RecordedAtUtc, Guid RecordedByUserId, SourceReport? Source);

/// <summary>A person's height, weight, hair, eyes and skin tone as facts, one for each value that a report gave or somebody typed (roadmap 1.29).</summary>
public static class NameDescriptorFacts
{
    /// <summary>The five fields of the catalog, in the order they are read.</summary>
    public static readonly IReadOnlyList<IndexFactField> Fields =
        NameDescriptors.Properties.Select(p => IndexFactCatalog.Of(typeof(Name)).First(f => f.Parts is [var part] && part.Property == p)).ToList();

    /// <param name="property">One of <see cref="NameDescriptors.Properties"/>.</param>
    public static IndexFactField FieldOf(string property) => Fields.First(f => f.Parts[0].Property == property);

    private static readonly List<string> Keys = Fields.Select(f => f.Key).ToList();

    /// <summary>The facts of the five, of these names.</summary>
    public static IQueryable<IndexFact> OfDescriptions(this IQueryable<IndexFact> facts) => facts.Where(f => f.SubjectType == MasterIndexTypes.Name && f.ItemId == null && Keys.Contains(f.Field));

    /// <summary>What the history of <paramref name="name"/> says, for a description from <paramref name="source"/> that is added to it.</summary>
    public static async Task<NameDescriptorPast> ReadPastAsync(IApplicationDbContext db, Name name, SourceReport? source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(name);

        // One that was undone or closed says nothing any more; one from a sealed report is still there, for a report that gives the same twice.
        var standing = (await db.IndexFacts.AsNoTracking().Where(f => f.SubjectId == name.Id).OfDescriptions().ToListAsync(cancellationToken))
            .Where(f => IndexFactOrder.IsOpen(f, NoReports)).ToList();
        var sealedReports = await IndexFactOrder.SealedReportsAsync(
            db, standing.SelectMany(f => new[] { f.SourceOwnerId, f.AlsoSourceOwnerId }).Append(source?.OwnerId), cancellationToken);
        var days = await IndexFactDays.ReadAsync(db, standing.Select(f => f.RecordedByAgencyId).Append(name.AgencyId), cancellationToken);
        return new NameDescriptorPast(
            days.Of(name.JurisdictionId, name.AgencyId, name.CreatedAt),
            Fields.ToDictionary(
                f => f.Parts[0].Property,
                f => (IReadOnlyList<NameDescriptorPast.Said>)InOrder(standing.Where(x => x.Field == f.Key), sealedReports, days), StringComparer.Ordinal),
            fromSealed: source is { } report && sealedReports.Contains(report.OwnerId));
    }

    /// <summary>
    /// The descriptions that the name's own page and print list, the oldest first; none while the name says what it said when it was made. What was recorded
    /// together is one of them. What came from a report closed to the reader is left out before anything is worked out (D15), and no merge is told of: what
    /// one brought reads as an edit, as what it took from another record is that record's history.
    /// <para>
    /// The current row says what the name shows. The release before chose by the day of the whole description: what a report gave late, for a day before the newest
    /// row, it left off the name, though no other fact says anything of that field since. That value stands in its own row alone, until the name shows it or a newer one.
    /// </para>
    /// </summary>
    /// <param name="name">One that the reader may open.</param>
    public static async Task<IReadOnlyList<NameDescription>> ReadListAsync(IApplicationDbContext db, Name name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(name);

        var facts = await db.IndexFacts.AsNoTracking().Where(f => f.SubjectId == name.Id).OfDescriptions().ToListAsync(cancellationToken);
        if (facts.Count == 0)
            return [];
        var reports = facts.SelectMany(f => new[] { f.SourceOwnerId, f.AlsoSourceOwnerId }).ToList();
        var closed = await AgencyScopeExtensions.ClosedSourcesAsync(db.Access, reports, cancellationToken);
        bool IsClosed(Guid? report) => report is { } id && closed.Contains(id);
        var days = await IndexFactDays.ReadAsync(db, facts.Select(f => f.RecordedByAgencyId).Append(name.AgencyId), cancellationToken);
        var histories = new IndexHistoryEntries(
            days, await IndexFactOrder.SealedReportsAsync(db, reports, cancellationToken), NoReports, new Dictionary<Guid, Guid>(), tellsErrors: false);

        var all = new List<(DateOnly Day, DateTime Then, IndexFactField Field, IndexHistoryEntry Entry, bool IsOnRecord)>();
        foreach (var field in Fields)
        {
            var of = facts.Where(f => f.Field == field.Key).ToLookup(f => f.ClosedByOrderLineId is not null || IsClosed(f.SourceOwnerId) || IsClosed(f.AlsoSourceOwnerId));
            var held = new IndexHeld(
                name.Id, ItemId: null, field, field.ValueOf(p => IndexFactField.Read(name, p)), IndexFactMaking.Of(name, field, DateTime.MinValue), Source: null);
            // The order within the field stands where the days and the times would say another: last is what the name shows.
            (DateOnly Day, DateTime Then) last = default;
            var told = new List<(DateOnly Day, DateTime Then, IndexHistoryEntry Entry)>();
            foreach (var entry in histories.Of(held, [.. of[false]], [.. of[true]], asShown: false))
            {
                // Of a value that no fact explains, nobody knows when or by whom. And one that a closed report gave, and the name still shows, is left out of the list whole.
                if (entry.RecordedAtUtc is not { } recordedAt
                    || entry.Kind != IndexFactKinds.First && !of[false].Any(f => f.RecordedAtUtc == recordedAt && f.Value == entry.Value))
                    continue;
                var day = entry.Date.CountsFrom ?? days.Of(name.JurisdictionId, entry.RecordedByAgencyId ?? name.AgencyId, recordedAt);
                last = day > last.Day ? (day, recordedAt) : (last.Day, recordedAt > last.Then ? recordedAt : last.Then);
                told.Add((last.Day, last.Then, entry));
            }
            var onRecord = OnRecord([.. told.Select(x => x.Entry)], held.Value.Value);
            all.AddRange(told.Select((x, at) => (x.Day, x.Then, field, x.Entry, IsOnRecord: at < onRecord)));
        }
        if (all.TrueForAll(x => x.Entry.Kind == IndexFactKinds.First))
            return [];

        var list = new List<NameDescription>();
        // What the row before says, and the same without what the name never showed.
        var (shown, recorded) = (new Dictionary<string, string?>(StringComparer.Ordinal), new Dictionary<string, string?>(StringComparer.Ordinal));
        var current = -1;
        foreach (var row in all.GroupBy(x => (x.Day, x.Then, x.Entry.RecordedAtUtc, x.Entry.RecordedByUserId, x.Entry.Source)).OrderBy(g => g.Key.Day).ThenBy(g => g.Key.Then))
        {
            var (field, first) = (row.First().Field, row.First().Entry);
            var isOnRecord = row.Any(x => x.IsOnRecord);
            var said = new Dictionary<string, string?>(isOnRecord ? recorded : shown, StringComparer.Ordinal);
            foreach (var x in row)
                said[x.Field.Parts[0].Property] = x.Entry.Value;
            // What a sealed report said, which a custodian reads, is never what the name shows, nor built on.
            if (!first.SealedSince)
            {
                shown = said;
                foreach (var x in row.Where(x => x.IsOnRecord))
                    recorded[x.Field.Parts[0].Property] = x.Entry.Value;
                if (isOnRecord)
                    current = list.Count;
            }
            list.Add(new NameDescription(
                facts.Find(f => f.Field == field.Key && f.RecordedAtUtc == first.RecordedAtUtc && f.Value == first.Value)?.Id ?? name.Id,
                row.Key.Day, IsCurrent: false, NameDescriptors.Of(p => said.GetValueOrDefault(p)), first.RecordedAtUtc!.Value, first.RecordedByUserId ?? Guid.Empty, first.Source));
        }
        if (current >= 0)
            list[current] = list[current] with { IsCurrent = true };
        return list;
    }

    /// <summary>
    /// How many of the entries of a field, the oldest first, lead to what the name shows. All of them, but where the newest say something else, the name never showed
    /// those, and it shows what the one before them says, or nothing where there is none.
    /// </summary>
    private static int OnRecord(List<IndexHistoryEntry> told, string? shows)
    {
        if (told.FindLast(e => !e.SealedSince) is not { } newest || newest.Value == shows)
            return told.Count;
        var last = told.FindLastIndex(e => !e.SealedSince && e.ShownFromUtc is not null);
        return (last < 0 ? null : told[last].Value) == shows ? last + 1 : told.Count;
    }

    /// <summary>
    /// What a name shows of one of the five, as the first fact of it (D5): for whoever writes a fact beside it past the save, where the name has none of that field
    /// yet. Null where the name shows nothing.
    /// </summary>
    public static async Task<IndexFact?> FirstAsync(IApplicationDbContext db, Name name, IndexFactField field, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        var shown = field.ValueOf(property => IndexFactField.Read(name, property));
        if (shown.IsBlank)
            return null;
        var origins = await NameValueOrigins.ReadAsync(db, [name.JurisdictionId], [name.Id], [], cancellationToken);
        var words = await WordsAsync(db, [name.JurisdictionId], [(field, shown.Value)], cancellationToken);
        return First(name, field, shown.Value!, words, origins.Of(name.Id, field.PartsOf(shown), before: false), await IndexFactDays.ReadAsync(db, [name.AgencyId], cancellationToken));
    }

    /// <param name="said">The merge or the proposal that gave it, where one did.</param>
    /// <param name="id">To find it again where it is copied; null for one of its own.</param>
    internal static IndexFact First(
        Name name, IndexFactField field, string value, IReadOnlyDictionary<Guid, string> words, NameValueOrigin said, IndexFactDays days, Guid? id = null)
    {
        var made = IndexFactMaking.Of(name, field, DateTime.MinValue); // a field whose past was kept before the store began
        return new IndexFact(
            SubjectOf(name), field.Key, new IndexFactValue(value, Label: LabelOf(field, value, words), RefersToNameId: said.FirstOnNameId), made.DateIn(days),
            IndexFactKinds.First, IndexFactSaidBy.Default, new IndexFactRecording(made.AtUtc, made.ByUserId, made.ByAgencyId, ShownFromUtc: made.AtUtc),
            IndexFactOrigin.Edit.Repeating(said.MergeId, said.ProposalId), source: null, id: id);
    }

    internal static IndexFactSubject SubjectOf(Name name) => new(name.JurisdictionId, MasterIndexTypes.Name, name.Id);

    /// <summary>How a color in it reads; null for a height or a weight.</summary>
    internal static string? LabelOf(IndexFactField field, string? value, IReadOnlyDictionary<Guid, string> words) =>
        field.LabelOf(_ => Guid.TryParse(value, out var id) ? id : null, words);

    /// <summary>The words of the colors among these values.</summary>
    internal static Task<Dictionary<Guid, string>> WordsAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> jurisdictions, IEnumerable<(IndexFactField Field, string? Value)> values, CancellationToken cancellationToken) =>
        IndexFactWords.ReadAsync(
            db, jurisdictions, values.Where(v => v.Value is not null && v.Field.Parts[0].Kind == IndexFactPartKind.Picklist).Select(v => Guid.Parse(v.Value!)).Distinct().ToList(), [],
            cancellationToken);

    private static readonly IReadOnlySet<Guid> NoReports = new HashSet<Guid>();

    // The sealed ones are set beside the others and not among them: what the record shows is decided without them.
    private static List<NameDescriptorPast.Said> InOrder(IEnumerable<IndexFact> facts, IReadOnlySet<Guid> sealedReports, IndexFactDays days)
    {
        var all = facts.ToLookup(f => IndexFactOrder.IsOpen(f, sealedReports));
        return
        [
            .. IndexFactOrder.Counted(all[false], days).Select(x => Say(x, isOpen: false)),
            .. IndexFactOrder.Counted(all[true], days).Select(x => Say(x, isOpen: true)),
        ];

        static NameDescriptorPast.Said Say((IndexFact Fact, DateOnly? Day) x, bool isOpen) => new(x.Day, x.Fact.Value, x.Fact.Source, isOpen);
    }
}
