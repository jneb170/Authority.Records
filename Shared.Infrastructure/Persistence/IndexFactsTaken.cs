using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.History;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// The facts that a merge takes its values from, and those an undoing goes back to (roadmap 1.29, D13): what the save writes of them has their date and
/// their reports, so it is closed and goes with the same report, and history does not say that the value began on the day of the merge.
/// </summary>
internal sealed class IndexFactsTaken
{
    /// <summary>When a value was true, and the reports that gave it.</summary>
    internal sealed record Told(IndexFactDate Date, IReadOnlyList<SourceReport> Sources);

    private readonly Dictionary<(Guid Of, string Field), object> _from;
    private readonly ILookup<(Guid Of, string Field), IndexFact> _facts;
    private readonly IReadOnlySet<Guid> _sealedReports;

    private IndexFactsTaken(Dictionary<(Guid, string), object> from, ILookup<(Guid, string), IndexFact> facts, IReadOnlySet<Guid> sealedReports) =>
        (_from, _facts, _sealedReports) = (from, facts, sealedReports);

    /// <summary>Whose days the dates are, for <see cref="IndexFactDays"/>.</summary>
    internal IEnumerable<Guid?> Agencies => _facts.SelectMany(g => g).Select(f => f.RecordedByAgencyId)
        .Concat(_from.Values.Select(of => (of as Name)?.AgencyId ?? (of as NameOrganizationContact)?.RecordedByAgencyId));

    /// <param name="takes">Each field that a merge or its undoing sets, and the record or the detail row it takes the value from.</param>
    internal static async Task<IndexFactsTaken> ReadAsync(
        AppDbContext db, List<((Guid Of, string Field) Key, object From)> takes, CancellationToken cancellationToken)
    {
        var fields = takes.Select(t => t.Key.Field).Distinct().ToList();
        var ofRows = takes.Where(t => t.From is NameProfileItem).SelectMany(t => new[] { t.Key.Of, IdOf(t.From) }).Distinct().ToList();
        var ofRecords = takes.Where(t => t.From is Name).SelectMany(t => new[] { t.Key.Of, IdOf(t.From) }).Distinct().ToList();
        // Tracked, so that what this save has marked as undone says so here.
        var facts = new List<IndexFact>();
        if (ofRecords.Count > 0)
            facts.AddRange(await db.IndexFacts.IgnoreQueryFilters()
                .Where(f => ofRecords.Contains(f.SubjectId) && f.ItemId == null && fields.Contains(f.Field)).ToListAsync(cancellationToken));
        if (ofRows.Count > 0)
            facts.AddRange(await db.IndexFacts.IgnoreQueryFilters()
                .Where(f => f.ItemId != null && ofRows.Contains(f.ItemId.Value) && fields.Contains(f.Field)).ToListAsync(cancellationToken));
        return new IndexFactsTaken(
            takes.ToDictionary(t => t.Key, t => t.From), facts.ToLookup(f => (f.ItemId ?? f.SubjectId, f.Field)),
            await IndexFactOrder.SealedReportsAsync(db, facts, cancellationToken));
    }

    private static Guid IdOf(object of) => of is Name name ? name.Id : ((NameProfileItem)of).Id;

    /// <summary>
    /// The date and the reports of a value that a merge, or its undoing, gives a field; null where it takes something off, which happens today. Of a value of
    /// several parts the merge may take one: then the two were true together from the later of their dates, and both reports are named. What somebody typed beside
    /// such a part before the merge was undone stays on the record, and counts from the day it was typed.
    /// </summary>
    /// <param name="first">What the field said before, where this save writes that too.</param>
    /// <param name="undone">The merge that this save undoes; null where it makes one.</param>
    /// <param name="madeOn">The date of a record or a detail row that has said the same since it was made (D5).</param>
    internal Told? Of(
        (Guid Of, string Field) key, IndexFactField field, IndexFactValue before, IndexFactValue after, IndexFact? first, Guid? undone,
        Func<object, IndexFactDate> madeOn, IndexFactDays days, DateOnly today)
    {
        var from = _from[key];
        var theirs = Open(_facts[(IdOf(from), field.Key)]);
        // An undoing goes back to the newest open fact as it was, also to one that says that the field had been emptied.
        var shown = undone is null ? null : theirs.LastOrDefault();
        if (shown is not null && (shown.Value, shown.Text) == (after.Value, after.Text))
            return new Told(IndexFactDate.Of(shown), SourcesOf(shown));

        var was = field.PartsOf(before);
        var now = field.PartsOf(after);
        var took = now.Where(p => was.GetValueOrDefault(p.Key) != p.Value).ToList();
        var typed = undone is { } merge ? TypedBeside(merge) : null;
        if (took.Count == 0)
            return typed is null ? null : new Told(IndexFactDate.Of(typed), [.. SourcesOf(typed).Concat(shown is null ? [] : SourcesOf(shown)).Distinct()]);
        var told = Newest(theirs, took) ?? Newest(Sorted(_facts[(IdOf(from), field.Key)].Where(f => f.UndoneAtUtc is null)), took)
            ?? new Told(theirs.Count == 0 ? madeOn(from) : IndexFactDate.RecordedOnOrBefore(today), (from as NameProfileItem)?.Source is { } report ? [report] : []);

        var kept = now.Except(took).ToList();
        if (kept.Count == 0 && typed is null)
            return told;
        var mine = typed is not null ? new Told(IndexFactDate.Of(typed), SourcesOf(typed))
            : first is not null ? new Told(IndexFactDate.Of(first), SourcesOf(first))
            : Newest(Open(_facts[key]), kept) ?? Newest(Sorted(_facts[key]), kept) ?? new Told(IndexFactDate.RecordedOnOrBefore(today), []);
        return new Told(IndexFactDate.Later(told.Date, mine.Date), [.. told.Sources.Concat(mine.Sources).Distinct()]);

        // The first of the last facts that all say what stays, among those that are undone with the merge as they hold what it gave as well.
        IndexFact? TypedBeside(Guid merge)
        {
            bool Stays(KeyValuePair<string, string> part) => was.GetValueOrDefault(part.Key) == now.GetValueOrDefault(part.Key);
            var stays = now.Where(Stays).ToHashSet();
            return _facts[key].OrderByDescending(f => f.RecordedAtUtc).ThenBy(f => f.Kind == IndexFactKinds.First)
                .TakeWhile(f => f.UndoneAtUtc is not null && !(f.Kind == IndexFactKinds.Merged && f.MergeId == merge) && stays.SetEquals(field.PartsOf(f.Value, f.Text).Where(Stays)))
                .LastOrDefault() ?? first;
        }

        IReadOnlyList<IndexFact> Sorted(IEnumerable<IndexFact> facts) => IndexFactOrder.ByWhatTheRecordShows(facts, days);
        IReadOnlyList<IndexFact> Open(IEnumerable<IndexFact> facts) => Sorted(facts.Where(f => IndexFactOrder.IsOpen(f, _sealedReports)));
        Told? Newest(IReadOnlyList<IndexFact> facts, List<KeyValuePair<string, string>> parts) =>
            facts.LastOrDefault(f => field.PartsOf(f.Value, f.Text) is { } held && parts.TrueForAll(p => held.GetValueOrDefault(p.Key) == p.Value)) is { } fact
                ? new Told(IndexFactDate.Of(fact), SourcesOf(fact)) : null;
    }

    private static List<SourceReport> SourcesOf(IndexFact fact) => [.. new[] { fact.Source, fact.AlsoSource }.OfType<SourceReport>()];
}
