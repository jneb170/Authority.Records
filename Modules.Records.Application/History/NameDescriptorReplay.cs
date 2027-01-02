using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <summary>
/// Works out from the old list of a name's descriptions (<see cref="Name.DescriptorHistory"/>) which values each row gave, as facts (roadmap 1.29, PR 2b-1). A row
/// holds all five values, those that its report had not given carried on from the row that was in effect then, so each row is compared with that one, in the
/// order they were recorded.
/// <para>
/// What a sealed report gave must never read as another's. A report added while that one was open carried its values on, and one added after the seal did not:
/// the orders say when each seal was put on and came off. Where that is not sure, a value that the sealed report's row holds as well is left out: the copy can
/// say less than there was, and never tells of what is closed.
/// </para>
/// </summary>
public static class NameDescriptorReplay
{
    /// <summary>The fact of one field that a row of the old list became: the same at every start, so nothing is copied twice.</summary>
    public static Guid IdOf(Guid entryId, string field) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"{entryId:N}|{field}")).AsSpan(0, 16));

    /// <summary>
    /// The names of the jurisdiction, also deleted ones, those merged into another, and those closed to whoever asks: the list of each has to be copied, and an order
    /// has to find each that its report described. What is read becomes facts, and who may see a fact is asked where it is read.
    /// </summary>
    private static IQueryable<Name> Whoever(IApplicationDbContext db) => db.Names.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility]).AsNoTracking();

    /// <summary>
    /// The names whose old list says that one of these reports described them, and those that a merge gave something of one: a merge's row names no report. The facts
    /// say it of every name whose list is copied; this finds the one that the last start could not copy.
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>> DescribedByAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> reports, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var names = await Whoever(db).SelectMany(n => n.DescriptorHistory)
            .Where(e => e.SourceOwnerId != null && reports.Contains(e.SourceOwnerId.Value)).Select(e => e.SubjectId).Distinct().ToListAsync(cancellationToken);
        return [.. names, .. (await MergedIntoAsync(db, names, cancellationToken)).Keys];
    }

    /// <summary>The names that these were merged into, also where that was undone, and those that one was merged into in turn: each with the one of these it came from.</summary>
    public static async Task<IReadOnlyDictionary<Guid, Guid>> MergedIntoAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(nameIds);
        var from = nameIds.Distinct().ToDictionary(id => id);
        for (var ids = from.Keys.ToList(); ids.Count > 0;)
            ids = [.. (await db.NameMerges.AsNoTracking().Where(m => ids.Contains(m.RetiredNameId))
                .Select(m => new { m.SurvivorNameId, m.RetiredNameId }).ToListAsync(cancellationToken))
                .Where(m => from.TryAdd(m.SurvivorNameId, from[m.RetiredNameId])).Select(m => m.SurvivorNameId)];
        return from.Where(f => f.Key != f.Value).ToDictionary();
    }

    /// <summary>The facts that are missing of these names' old lists. Nothing is written.</summary>
    /// <param name="nameIds">Of one jurisdiction, deleted and retired ones as well. With those merged into them that are not copied yet: a merge's value has the report it had there.</param>
    public static async Task<IReadOnlyList<IndexFact>> ReadAsync(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(nameIds);

        var ids = nameIds.ToList();
        var names = await Whoever(db).Include(n => n.DescriptorHistory)
            .Where(n => n.JurisdictionId == jurisdictionId && ids.Contains(n.Id)).ToListAsync(cancellationToken);
        var entries = names.SelectMany(n => n.DescriptorHistory).ToList();
        if (entries.Count == 0)
            return [];

        var properties = NameDescriptors.Properties.ToList();
        var merges = await db.NameMerges.AsNoTracking().Include(m => m.Entries)
            .Where(m => m.JurisdictionId == jurisdictionId && ids.Contains(m.SurvivorNameId)
                && m.Entries.Any(e => e.Kind == NameMergeEntryKinds.Field && e.FieldKey != null && properties.Contains(e.FieldKey))).ToListAsync(cancellationToken);
        var retired = merges.Select(m => m.RetiredNameId).Except(ids).ToList();
        if (retired.Count > 0)
            names.AddRange(await Whoever(db).Where(n => n.JurisdictionId == jurisdictionId && retired.Contains(n.Id)).ToListAsync(cancellationToken));

        var all = ids.Concat(retired).ToList();
        var facts = await db.IndexFacts.AsNoTracking().OfDescriptions().Where(f => all.Contains(f.SubjectId)).ToListAsync(cancellationToken);
        // By their ids alone: one that an order has moved since is on another name, and was copied all the same.
        var made = entries.SelectMany(e => NameDescriptorFacts.Fields.Select(f => IdOf(e.Id, f.Key))).ToList();
        var copied = await db.IndexFacts.Where(f => made.Contains(f.Id)).Select(f => f.Id).ToHashSetAsync(cancellationToken);

        var replay = new Replay(
            names, merges, facts, copied,
            await Seals.ReadAsync(db, entries.Select(e => e.SourceOwnerId).Concat(facts.SelectMany(f => new[] { f.SourceOwnerId, f.AlsoSourceOwnerId })), cancellationToken),
            await NameValueOrigins.ReadAsync(db, [jurisdictionId], ids, [], cancellationToken, undoneToo: true),
            await IndexFactDays.ReadAsync(db, names.Select(n => (Guid?)n.AgencyId).Concat(facts.Select(f => f.RecordedByAgencyId)), cancellationToken),
            await NameDescriptorFacts.WordsAsync(
                db, [jurisdictionId], entries.SelectMany(e => NameDescriptorFacts.Fields.Select(f => (f, e.Descriptors.Find(f.Parts[0].Property)))), cancellationToken));
        foreach (var entry in entries.OrderBy(e => e.RecordedAtUtc).ThenBy(e => e.EffectiveDate).ThenBy(e => e.Id))
            replay.Take(entry);
        return replay.Missing;
    }

    private sealed class Replay(
        List<Name> names, List<NameMerge> merges, List<IndexFact> facts, HashSet<Guid> copied, Seals seals, NameValueOrigins origins, IndexFactDays days,
        IReadOnlyDictionary<Guid, string> words)
    {
        private readonly Dictionary<Guid, Name> _names = names.ToDictionary(n => n.Id);
        private readonly ILookup<Guid, (NameMerge Merge, IReadOnlyDictionary<string, string> Gave)> _merges =
            merges.ToLookup(m => m.SurvivorNameId, m => (m, NameValueOrigins.GivenBy(m)));
        private readonly Dictionary<(Guid Name, string Field), List<IndexFact>> _facts =
            facts.GroupBy(f => (f.SubjectId, f.Field)).ToDictionary(g => g.Key, g => g.ToList());
        private readonly Dictionary<Guid, List<NameDescriptorEntry>> _before = [];
        private readonly List<IndexFact> _missing = [];

        public IReadOnlyList<IndexFact> Missing => _missing;

        /// <summary>The next row, by when it was recorded.</summary>
        public void Take(NameDescriptorEntry entry)
        {
            var name = _names[entry.SubjectId];
            if (!_before.TryGetValue(name.Id, out var before))
                _before[name.Id] = before = [];
            // One of which there is a fact was copied at another start. It is in the facts, and the rows after it are compared with it all the same.
            if (!NameDescriptorFacts.Fields.Any(f => copied.Contains(IdOf(entry.Id, f.Key))))
                foreach (var fact in FactsOf(entry, name, before))
                {
                    Of(name.Id, fact.Field).Add(fact);
                    _missing.Add(fact);
                }
            before.Add(entry);
        }

        private List<IndexFact> Of(Guid nameId, string field) => _facts.TryGetValue((nameId, field), out var of) ? of : _facts[(nameId, field)] = [];

        private List<IndexFact> FactsOf(NameDescriptorEntry entry, Name name, List<NameDescriptorEntry> before)
        {
            // What the name said when it was made, which the release before wrote down with the first change.
            var isFirst = before.Count == 0 && entry.SourceOwnerId is null && (entry.RecordedAtUtc - name.CreatedAt).Duration() < TimeSpan.FromSeconds(1);
            var day = DateOnly.FromDateTime(entry.EffectiveDate);
            var written = new List<IndexFact>();
            foreach (var field in NameDescriptorFacts.Fields)
            {
                var property = field.Parts[0].Property;
                var value = entry.Descriptors.Find(property);
                var fact = !isFirst ? Given(entry, name, before, day, field, property, value)
                    // Only where the history says nothing of the field yet: with its first fact goes what was there before.
                    : value is null || Of(name.Id, field.Key).Count > 0 ? null
                    : NameDescriptorFacts.First(
                        name, field, value, words, origins.Of(name.Id, Parts(property, value), before: false, atUtc: entry.RecordedAtUtc), days, IdOf(entry.Id, field.Key));
                if (fact is not null)
                    written.Add(fact);
            }
            return written;
        }

        private IndexFact? Given(
            NameDescriptorEntry entry, Name name, List<NameDescriptorEntry> before, DateOnly day, IndexFactField field, string property, string? value)
        {
            var (at, source) = (entry.RecordedAtUtc, entry.Source);
            // A report never took anything off, and what it left out was carried on.
            if (value is null && source is not null)
                return null;
            var earlier = before.Where(e => e.EffectiveDate <= entry.EffectiveDate).OrderBy(e => e.EffectiveDate).ThenBy(e => e.RecordedAtUtc).ToList();
            var wasSealed = seals.IsSealed(entry.SourceOwnerId, at);
            // What it was added to: for a report that was sealed by then all there was, and for any other what no sealed one had given.
            if (earlier.LastOrDefault(e => wasSealed || !seals.IsSealed(e.SourceOwnerId, at))?.Descriptors.Find(property) == value)
                return null;

            var merge = source is null ? MergeOf(name.Id, property, value, at) : null;
            var told = merge is null ? null : ToldOf(merge, name.Id, field, value, at);
            if (told is null && before.Exists(e => e.Source != source && seals.IsInDoubt(e.SourceOwnerId, at) && e.Descriptors.Find(property) == value))
                return null;

            var of = Standing(name.Id, field.Key, at).Where(x => !(x.Day > day)).ToList();
            var said = of.Where(x => !IsFromSealedAt(x.Fact, at)).Select(x => x.Fact).LastOrDefault();
            // The facts say so already, which the row does not know of: the release before keeps no facts of these, and what it shows can be from one, sealed or
            // not. Where the list itself had the value from a report that was sealed by then, that release took it off, and what it shows after is typed.
            var wasTakenOff = before.Exists(e => seals.IsSealed(e.SourceOwnerId, at) && e.Descriptors.Find(property) == value);
            if (merge is null && (source is null
                    ? said?.Value == value || !wasTakenOff && of.LastOrDefault().Fact?.Value == value
                    : of.Exists(x => x.Fact.Value == value && x.Day == day && x.Fact.Source == source)))
                return null;

            var origin = source is not null ? IndexFactOrigin.Report
                : merge is null ? IndexFactOrigin.Edit : merge.Undoes ? IndexFactOrigin.Unmerge(merge.Id) : IndexFactOrigin.Merge(merge.Id);
            var from = source is null ? origins.Of(name.Id, Parts(property, value), before: false, merge?.Id, at) : null;
            var fact = new IndexFact(
                NameDescriptorFacts.SubjectOf(name), field.Key, new IndexFactValue(value, Label: NameDescriptorFacts.LabelOf(field, value, words), RefersToNameId: from?.FirstOnNameId),
                told?.Date ?? (source is null && day >= days.Of(name.JurisdictionId, name.AgencyId, at) ? IndexFactDate.RecordedOn(day) : IndexFactDate.SeenOn(day)),
                value is null ? IndexFactKinds.Emptied
                    : merge is not null ? merge.Undoes ? IndexFactKinds.Unmerged : IndexFactKinds.Merged
                    : said?.Value is not { } inEffect ? IndexFactKinds.Filled : inEffect == value ? IndexFactKinds.SeenAgain : IndexFactKinds.Changed,
                IndexFactSaidBy.Default,
                new IndexFactRecording(
                    at, entry.RecordedByUserId == Guid.Empty ? null : entry.RecordedByUserId, AgencyId: null,
                    ShownFromUtc: wasSealed || before.Exists(e => e.EffectiveDate > entry.EffectiveDate && !seals.IsSealed(e.SourceOwnerId, at)) ? null : at),
                origin.Repeating(from?.MergeId, from?.ProposalId), source ?? told?.Sources.ElementAtOrDefault(0), told?.Sources.ElementAtOrDefault(1), IdOf(entry.Id, field.Key));
            // What a merge gave was never true of the name once it is undone, whoever typed it again meanwhile (D13).
            if (merge?.Undoes != true && fact.MergeId is { } gave && _merges[name.Id].FirstOrDefault(m => m.Merge.Id == gave).Merge?.UnmergedAtUtc is { } undone)
                fact.MarkUndone(undone);
            return fact;
        }

        private sealed record OfMerge(Guid Id, bool Undoes, Guid RetiredNameId);

        /// <summary>The merge that wrote the row, or whose undoing did, if it is where this value came from.</summary>
        private OfMerge? MergeOf(Guid nameId, string property, string? value, DateTime at)
        {
            OfMerge? found = null;
            var nearest = DateTime.MaxValue;
            foreach (var (merge, gave) in _merges[nameId].Where(m => m.Gave.ContainsKey(property)))
                if (gave[property] == value)
                    Ask(merge.MergedAtUtc, merge, undoes: false);
                else if (merge.UnmergedAtUtc is { } undone)
                    Ask(undone, merge, undoes: true);
            return found;

            void Ask(DateTime utc, NameMerge merge, bool undoes)
            {
                if (utc < at || utc - at > NameValueOrigins.BeforeItsOwnTime || utc >= nearest)
                    return;
                (nearest, found) = (utc, new OfMerge(merge.Id, undoes, merge.RetiredNameId));
            }
        }

        private sealed record Told(IndexFactDate Date, IReadOnlyList<SourceReport> Sources);

        /// <summary>
        /// The date and the reports that the value had where it was taken from, as a save writes them (<c>IndexFactsTaken</c>): so it is closed, and goes, with the same
        /// report. Null where nothing says so.
        /// </summary>
        private Told? ToldOf(OfMerge merge, Guid nameId, IndexFactField field, string? value, DateTime at)
        {
            var from = merge.Undoes ? nameId : merge.RetiredNameId;
            var theirs = Standing(from, field.Key, at).Select(x => x.Fact).Where(f => !merge.Undoes || f.MergeId != merge.Id).ToList();
            if (theirs.FindLast(f => f.Value == value) is { } fact)
                return new Told(IndexFactDate.Of(fact), [.. new[] { fact.Source, fact.AlsoSource }.OfType<SourceReport>()]);
            return theirs.Count == 0 && value is not null && _names.TryGetValue(from, out var name)
                ? new Told(IndexFactMaking.Of(name, field, DateTime.MinValue).DateIn(days), []) : null;
        }

        /// <summary>The facts of a field that were there then and not undone yet, in the order that decides what the name shows; those of sealed reports too.</summary>
        private List<(IndexFact Fact, DateOnly? Day)> Standing(Guid nameId, string field, DateTime at) =>
            [.. IndexFactOrder.Counted(Of(nameId, field).Where(f => f.RecordedAtUtc <= at && !(f.UndoneAtUtc <= at)), days)];

        private bool IsFromSealedAt(IndexFact fact, DateTime at) =>
            fact.ClosedByOrderLineId is not null || seals.IsSealed(fact.SourceOwnerId, at) || seals.IsSealed(fact.AlsoSourceOwnerId, at);

        private static Dictionary<string, string> Parts(string property, string? value) =>
            value is null ? [] : new Dictionary<string, string>(StringComparer.Ordinal) { [property] = value };
    }

    /// <summary>Which reports a court had sealed at a time, and which are sealed now.</summary>
    private sealed class Seals(IReadOnlySet<Guid> now, ILookup<Guid, (DateTime FromUtc, DateTime? UntilUtc)> times)
    {
        /// <summary>A row written while the order was being carried out can have carried on what the report gave, and so can any where no order left says when that was.</summary>
        private static readonly TimeSpan CarryingOut = TimeSpan.FromMinutes(10);

        /// <summary>Whether it was sealed at that time is not sure. Asked of one whose seal came off since as well: another order can close or remove it yet.</summary>
        public bool IsInDoubt(Guid? report, DateTime at) => report is { } id
            && (times.Contains(id) ? times[id].Any(t => t.FromUtc <= at && at - t.FromUtc < CarryingOut) : now.Contains(id));

        /// <summary>One that is sealed, and no order left says since when, counts as sealed all along.</summary>
        public bool IsSealed(Guid? report, DateTime at) => report is { } id
            && (times.Contains(id) ? times[id].Any(t => t.FromUtc <= at && !(t.UntilUtc <= at)) : now.Contains(id));

        public static async Task<Seals> ReadAsync(IApplicationDbContext db, IEnumerable<Guid?> reportIds, CancellationToken cancellationToken)
        {
            var reports = reportIds.OfType<Guid>().Distinct().ToList();
            var now = await IndexFactOrder.SealedReportsAsync(db, reports.Select(id => (Guid?)id), cancellationToken);
            // Any agency's: a report of another one can have described the name too.
            var orders = reports.Count == 0 ? [] : await db.CourtOrders.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
                .Where(o => o.CarriedOutAtUtc != null && o.ScopeLines.Any(l => reports.Contains(l.RecordId) && (l.Disposition == CourtOrders.Seal || l.RetainClosed == true)))
                .Select(o => new
                {
                    o.Effect, o.CarriedOutAtUtc, LiftedAtUtc = o.Lift!.ConfirmedAtUtc,
                    Lines = o.ScopeLines.Where(l => reports.Contains(l.RecordId)).Select(l => new { l.RecordId, l.Disposition, l.RetainClosed, l.EndedAtUtc }).ToList(),
                }).ToListAsync(cancellationToken);
            return new Seals(now, orders
                .SelectMany(o => o.Lines
                    .Where(l => l.Disposition == CourtOrders.Seal ? o.Effect == CourtOrders.Seal : l is { Disposition: CourtOrders.Retain, RetainClosed: true })
                    .Select(l => (l.RecordId, From: o.CarriedOutAtUtc!.Value, Until: l.Disposition == CourtOrders.Seal ? o.LiftedAtUtc : l.EndedAtUtc)))
                .ToLookup(x => x.RecordId, x => (x.From, x.Until)));
        }
    }
}
