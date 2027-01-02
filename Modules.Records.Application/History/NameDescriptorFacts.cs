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

        var all = new List<(DateOnly Day, DateTime Then, IndexFactField Field, IndexHistoryEntry Entry)>();
        foreach (var field in Fields)
        {
            var of = facts.Where(f => f.Field == field.Key).ToLookup(f => f.ClosedByOrderLineId is not null || IsClosed(f.SourceOwnerId) || IsClosed(f.AlsoSourceOwnerId));
            var held = new IndexHeld(
                name.Id, ItemId: null, field, field.ValueOf(p => IndexFactField.Read(name, p)), IndexFactMaking.Of(name, field, DateTime.MinValue), Source: null);
            // The order within the field stands where the days and the times would say another: last is what the name shows.
            (DateOnly Day, DateTime Then) last = default;
            foreach (var entry in histories.Of(held, [.. of[false]], [.. of[true]], asShown: false))
            {
                // Of a value that no fact explains, nobody knows when or by whom. And one that a closed report gave, and the name still shows, is left out of the list whole.
                if (entry.RecordedAtUtc is not { } recordedAt
                    || entry.Kind != IndexFactKinds.First && !of[false].Any(f => f.RecordedAtUtc == recordedAt && f.Value == entry.Value))
                    continue;
                var day = entry.Date.CountsFrom ?? days.Of(name.JurisdictionId, entry.RecordedByAgencyId ?? name.AgencyId, recordedAt);
                last = day > last.Day ? (day, recordedAt) : (last.Day, recordedAt > last.Then ? recordedAt : last.Then);
                all.Add((last.Day, last.Then, field, entry));
            }
        }
        if (all.TrueForAll(x => x.Entry.Kind == IndexFactKinds.First))
            return [];

        var list = new List<NameDescription>();
        var shown = new Dictionary<string, string?>(StringComparer.Ordinal);
        var current = -1;
        foreach (var row in all.GroupBy(x => (x.Day, x.Then, x.Entry.RecordedAtUtc, x.Entry.RecordedByUserId, x.Entry.Source)).OrderBy(g => g.Key.Day).ThenBy(g => g.Key.Then))
        {
            var (field, first) = (row.First().Field, row.First().Entry);
            var said = new Dictionary<string, string?>(shown, StringComparer.Ordinal);
            foreach (var (_, _, of, entry) in row)
                said[of.Parts[0].Property] = entry.Value;
            // What a sealed report said, which a custodian reads, is never what the name shows, nor built on.
            if (!first.SealedSince)
                (shown, current) = (said, list.Count);
            list.Add(new NameDescription(
                facts.Find(f => f.Field == field.Key && f.RecordedAtUtc == first.RecordedAtUtc && f.Value == first.Value)?.Id ?? name.Id,
                row.Key.Day, IsCurrent: false, NameDescriptors.Of(p => said.GetValueOrDefault(p)), first.RecordedAtUtc!.Value, first.RecordedByUserId ?? Guid.Empty, first.Source));
        }
        if (current >= 0)
            list[current] = list[current] with { IsCurrent = true };
        return list;
    }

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
