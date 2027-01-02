using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Records.Application.History;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Writes the facts of a save (roadmap 1.29, D4 and D5): every field of an index record, or of one of its detail rows, that holds something else than what
/// was read becomes a dated fact in the same transaction, so no command can forget it. What the save can't know, that it is a merge or takes a proposed
/// update, the record says (<see cref="IHasIndexHistory"/>).
/// <para>
/// A new record gets no facts. With the first fact of a field goes what the record said before, unless that was blank, so a record that never changes
/// takes no space.
/// </para>
/// <para>
/// What a merge brought names the merge in every fact that holds it, and has the date and the reports of the fact it was taken from; undoing the merge marks
/// them all (D13, <see cref="NameMergeFacts"/>).
/// </para>
/// <para>
/// What a report gives for a day of its own is written whether or not the record shows it (<see cref="IndexFactOriginsSaid.Given"/>), and is that report's
/// alone: no merge or proposal that said the same is named in it, so it stays when they go.
/// </para>
/// </summary>
internal static class IndexFactCapture
{
    /// <param name="Before">What the field held when it was read.</param>
    /// <param name="Source">The report a detail row says it came from, before and now.</param>
    /// <param name="Given">What was given for a day, which the record need not show; <paramref name="Before"/> is what the record held all the same.</param>
    private sealed record Change(
        EntityEntry Entry, IndexFactField Field, Name? Owner, IndexFactSubject Subject, IndexFactValue Before, IndexFactValue After,
        IndexFactOrigin Origin, SourceReport? SourceBefore, SourceReport? Source, IndexFactGiven? Given = null)
    {
        /// <summary>The record or the detail row, and the field of it.</summary>
        public (Guid Of, string Field) Key => (Subject.ItemId ?? Subject.Id, Field.Key);
    }

    /// <param name="written">The facts that earlier saves of this context added, which this one brings up to date.</param>
    internal static async Task ApplyAsync(
        AppDbContext db, List<IndexFact> written, Guid? userId, Guid? agencyId, CancellationToken cancellationToken)
    {
        // A save that failed left its facts here, and what it was to save may have changed since: they are written again from what this one saves.
        foreach (var fact in written)
            if (db.Entry(fact) is { State: EntityState.Added } left)
                left.State = EntityState.Detached;
        written.Clear();

        var merges = MergesUnderWay(db);
        foreach (var merge in merges.Where(m => m.IsUndone))
            await MarkUndoneAsync(db, merge, cancellationToken);
        var changes = Changes(db);
        if (changes.Count == 0)
            return;

        var now = DateTime.UtcNow;
        var held = await HeldAsync(db, changes, cancellationToken);
        bool NeedsFirst(Change change) => !change.Before.IsBlank && !held.ContainsKey(change.Key);
        // No row: no record here is older than the store.
        var beganAtUtc = changes.Exists(c => NeedsFirst(c) || IsByMerge(c))
            ? await db.IndexFactStates.AsNoTracking().Select(s => (DateTime?)s.BeganAtUtc).SingleOrDefaultAsync(cancellationToken) ?? DateTime.MinValue : default;
        var taken = await IndexFactsTaken.ReadAsync(db, changes.Where(IsByMerge).Select(c => (c.Key, TakenFrom(db, c, merges))).ToList(), cancellationToken);
        var days = await DaysAsync(db, changes, taken, agencyId, cancellationToken);
        var words = await WordsAsync(db, changes, cancellationToken);
        var own = changes.Where(c => c.Subject.ItemId is null).Select(c => c.Subject).ToList();
        var origins = own.Count == 0 ? null : await NameValueOrigins.ReadAsync(
            db, own.Select(s => s.JurisdictionId).Distinct().ToList(), own.Select(s => s.Id).Distinct().ToList(), merges, cancellationToken);
        var contacts = changes.Where(c => c.Entry.Entity is NameOrganizationContact && !IsByMerge(c)).Select(c => c.Subject).ToList();
        var ofContacts = contacts.Count == 0 ? [] : await NameMergeFacts.GivenToContactsAsync(db, contacts, cancellationToken);
        NameValueOrigin? Said(Change change, IndexFactValue value, bool before, Guid? madeBy = null)
        {
            var parts = change.Field.PartsOf(value);
            return change.Subject.ItemId is not { } row ? origins!.Of(change.Subject.Id, parts, before, madeBy)
                // The start or the end that a merge gave a contact it kept once, with something else typed beside it.
                : ofContacts.Where(g => g.Row == row && g.Gave.Any(p => parts.GetValueOrDefault(p.Key) == p.Value)).Select(g => new NameValueOrigin(g.MergeId, null, null)).FirstOrDefault();
        }
        foreach (var change in changes)
        {
            var (entry, field, owner, subject) = (change.Entry, change.Field, change.Owner, change.Subject);
            var newest = held.GetValueOrDefault(change.Key);
            IndexFact? first = null;
            if (NeedsFirst(change))
            {
                first = First(change, beganAtUtc, days, field.LabelOf(name => entry.Property(name).OriginalValue, words), Said(change, change.Before, before: true));
                // What the record said until the merge was undone was the merge's: only such a value goes back.
                if (change.Origin.Undoes)
                    first.MarkUndone(merges.First(m => m.Id == change.Origin.MergeId).UnmergedAtUtc ?? now);
                written.Add(first);
                held[change.Key] = newest = first.LatestOn;
            }
            if (change.Given is { } given)
            {
                // Its own, unless somebody typed it from no report: an edit for a day that may be past.
                var repeats = given.Source is null ? Said(change, change.After, before: false) : null;
                written.Add(new IndexFact(
                    subject, field.Key,
                    change.After with { Label = field.LabelOf(_ => Guid.TryParse(given.Value, out var id) ? id : null, words), RefersToNameId = repeats?.FirstOnNameId },
                    IndexFactDate.SeenOn(given.Day), KindOf(change), IndexFactSaidBy.Default,
                    new IndexFactRecording(now, userId, agencyId, ShownFromUtc: given.IsShown ? now : null),
                    change.Origin.Repeating(repeats?.MergeId, repeats?.ProposalId), given.Source, id: given.FactId));
                continue;
            }
            // Agencies in two zones share the record: a change dated before what it replaces would leave the history saying that the old value is the current one.
            var today = days.Of(subject.JurisdictionId, agencyId ?? owner?.AgencyId, now);
            var day = newest > today ? newest.Value : today;
            var said = Said(change, change.After, before: false, change.Origin.MergeId);
            var after = change.After with
            {
                Label = field.LabelOf(name => entry.Property(name).CurrentValue, words),
                RefersToNameId = change.After.RefersToNameId ?? said?.FirstOnNameId,
            };
            var told = IsByMerge(change)
                ? taken.Of(change.Key, field, change.Before, change.After, first, change.Origin.Undoes ? change.Origin.MergeId : null, of => MadeOn(of, field), days, today) : null;
            List<SourceReport> sources = [.. new[] { change.Source }.OfType<SourceReport>().Concat(told?.Sources ?? []).Distinct()];
            var kind = KindOf(change);
            written.Add(new IndexFact(
                subject, field.Key, after, told?.Date ?? IndexFactDate.RecordedOn(day),
                kind, kind == IndexFactKinds.Changed && field.Identity ? IndexFactSaidBy.Nobody : IndexFactSaidBy.Default,
                new IndexFactRecording(now, userId, agencyId, ShownFromUtc: now), change.Origin.Repeating(said?.MergeId, said?.ProposalId),
                sources.ElementAtOrDefault(0), sources.ElementAtOrDefault(1)));
        }
        db.AddRange(written);

        IndexFactDate MadeOn(object of, IndexFactField field) =>
            Made(of, of as Name ?? changes.Find(c => ReferenceEquals(c.Entry.Entity, of))?.Owner, field, beganAtUtc).DateIn(days);
    }

    private static bool IsByMerge(Change change) => change.Origin is { Code: IndexFactOrigins.Merge, IsSameLink: false };

    /// <summary>The merges this save makes or undoes.</summary>
    private static List<NameMerge> MergesUnderWay(AppDbContext db) =>
        db.ChangeTracker.Entries<NameMerge>()
            .Where(e => e.State == EntityState.Added
                || e.State == EntityState.Modified && e.Entity.IsUndone && e.Property(m => m.UnmergedAtUtc).OriginalValue is null)
            .Select(e => e.Entity).ToList();

    /// <summary>What a merge took a value from: the retired record, or its detail row that said the same; for an undoing, what the record or the row said itself.</summary>
    private static object TakenFrom(AppDbContext db, Change change, List<NameMerge> merges)
    {
        if (change.Origin.Undoes)
            return change.Entry.Entity;
        if (change.Origin.TakenFromItemId is { } row)
            return db.ChangeTracker.Entries<NameProfileItem>().First(e => e.Entity.Id == row).Entity;
        var retired = merges.First(m => m.Id == change.Origin.MergeId).RetiredNameId;
        return db.ChangeTracker.Entries<Name>().First(e => e.Entity.Id == retired).Entity;
    }

    /// <summary>Everything that holds what the merge gave was never true of the survivor (D13). It did say it, so the facts stay, for what the record showed on a day (D11).</summary>
    private static async Task MarkUndoneAsync(AppDbContext db, NameMerge merge, CancellationToken cancellationToken)
    {
        var (id, survivor, since) = (merge.Id, merge.SurvivorNameId, merge.MergedAtUtc);
        var facts = await db.IndexFacts.IgnoreQueryFilters().Where(f => f.MergeId == id).ToListAsync(cancellationToken);
        facts.AddRange(await db.IndexFacts.IgnoreQueryFilters()
            .Where(f => f.SubjectId == survivor && f.ItemId == null && f.RecordedAtUtc >= since && f.MergeId != id).ToListAsync(cancellationToken));
        var given = NameValueOrigins.GivenBy(merge);
        foreach (var fact in facts.Where(f => NameMergeFacts.Holds(f, merge, given) && !IsStillSaid(f)))
            fact.MarkUndone(merge.UnmergedAtUtc!.Value);

        // A contact that the merge kept once keeps its dates where somebody has changed them, or looked the row over, since.
        bool IsStillSaid(IndexFact fact)
        {
            if (fact.ItemId is not { } row || db.ChangeTracker.Entries<NameProfileItem>().FirstOrDefault(e => e.Entity.Id == row) is not { } entry
                || IndexFactCatalog.Find(fact.SubjectType, fact.Field) is not { } field)
                return false;
            var said = field.ValueOf(p => entry.Property(p).CurrentValue);
            var gave = merge.EntriesOf(NameMergeEntryKinds.KeptContact).Where(e => e.ItemId == row).SelectMany(e => NameMergeFacts.GivenToContact(e.PreviousValue, e.MergedValue)).ToList();
            return gave.Count == 0 ? said.Value == fact.Value : gave.TrueForAll(p => field.PartsOf(said).GetValueOrDefault(p.Key) == p.Value);
        }
    }

    /// <summary>What this save changes of the fields of the catalog.</summary>
    private static List<Change> Changes(AppDbContext db)
    {
        var changed = db.ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Modified && IndexFactCatalog.Of(e.Metadata.ClrType).Count > 0).ToList();
        var changes = GivenFor(db);
        if (changed.Count == 0)
            return changes;

        var shown = changes.Where(c => c.Given!.IsShown).Select(c => c.Key).ToHashSet();
        var names = db.ChangeTracker.Entries<Name>().ToDictionary(e => e.Entity.Id, e => e.Entity);
        foreach (var entry in changed)
        {
            var item = entry.Entity as NameProfileItem;
            var owner = entry.Entity as Name ?? names.GetValueOrDefault(item!.NameId);
            var subject = item is null
                ? new IndexFactSubject(owner!.JurisdictionId, MasterIndexTypes.Name, owner.Id)
                : new IndexFactSubject(item.JurisdictionId, MasterIndexTypes.Name, item.NameId, item.Id);
            var (sourceBefore, source) = item is null ? (null, null) : (SourceOf(entry, e => e.OriginalValue), item.Source);
            foreach (var field in IndexFactCatalog.Of(entry.Metadata.ClrType))
            {
                // What changed the field was given for a day, and is written as that.
                if (item is null && shown.Contains((subject.Id, field.Key)))
                    continue;
                var origin = (item is null
                        ? owner!.HistoryOrigins.ForProperties(field.Parts.Select(p => p.Property).Where(p => !Equals(entry.Property(p).OriginalValue, entry.Property(p).CurrentValue)))
                        : owner?.HistoryOrigins.ForItem(item.Id))
                    ?? (source != sourceBefore ? IndexFactOrigin.Report : IndexFactOrigin.Edit);
                var (before, after) = (field.ValueOf(Before), field.ValueOf(Now));
                if (before == after)
                {
                    // Another report says the same: the row says it came from that one now, and the first one is not forgotten.
                    if (source is not null && source != sourceBefore && !after.IsBlank)
                        changes.Add(new Change(entry, field, owner, subject, before, after, origin, sourceBefore, source));
                    continue;
                }
                // The record it names was merged into the one it names now, or split from it again: the same employer, the same contact (D13).
                if (origin.IsSameLink && field.ValueOf(Linkless(Before)) == field.ValueOf(Linkless(Now)))
                    continue;
                changes.Add(new Change(entry, field, owner, subject, before, after, origin, sourceBefore, source));

                Func<string, object?> Linkless(Func<string, object?> read) => property =>
                    field.Parts.First(p => p.Property == property).Kind == IndexFactPartKind.OtherName ? null : read(property);
            }

            object? Before(string property) => entry.Property(property).OriginalValue;
            object? Now(string property) => entry.Property(property).CurrentValue;
        }
        return changes;
    }

    /// <summary>What was given for a day, also where the record goes on showing something else, and so is not changed by this save.</summary>
    private static List<Change> GivenFor(AppDbContext db) =>
        db.ChangeTracker.Entries<Name>().Where(e => e.State is EntityState.Modified or EntityState.Unchanged)
            .SelectMany(entry => entry.Entity.HistoryOrigins.Given.Select(given =>
            {
                var field = IndexFactCatalog.Of(typeof(Name)).First(f => f.Parts is [var part] && part.Property == given.Property);
                return new Change(
                    entry, field, entry.Entity, new IndexFactSubject(entry.Entity.JurisdictionId, MasterIndexTypes.Name, entry.Entity.Id),
                    field.ValueOf(p => entry.Property(p).OriginalValue), new IndexFactValue(given.Value),
                    given.Source is null ? IndexFactOrigin.Edit : IndexFactOrigin.Report, SourceBefore: null, given.Source, given);
            })).ToList();

    private static SourceReport? SourceOf(EntityEntry item, Func<PropertyEntry, object?> read) =>
        read(item.Property(nameof(NameProfileItem.SourceOwnerType))) is string type && read(item.Property(nameof(NameProfileItem.SourceOwnerId))) is Guid id
            ? new SourceReport(type, id) : null;

    private static string KindOf(Change change) =>
        change.Given is { } given ? given.InEffect is not { } inEffect ? IndexFactKinds.Filled : inEffect == given.Value ? IndexFactKinds.SeenAgain : IndexFactKinds.Changed
        : change.After.IsBlank ? IndexFactKinds.Emptied
        : change.Before == change.After ? IndexFactKinds.SeenAgain
        : change.Origin is { Code: IndexFactOrigins.Merge, Undoes: true } ? IndexFactKinds.Unmerged
        : change.Origin.Code == IndexFactOrigins.Merge ? IndexFactKinds.Merged
        : change.Before.IsBlank ? IndexFactKinds.Filled
        : IndexFactKinds.Changed;

    /// <summary>
    /// What the record said before its first fact of the field (D5): since the record was made, by whoever made it. Where the record is older than the
    /// store it may have said something else before that, which nobody kept: then since the store began at the latest, and nobody is named for it.
    /// </summary>
    private static IndexFact First(Change change, DateTime beganAtUtc, IndexFactDays days, string? label, NameValueOrigin? said)
    {
        var made = Made(change.Entry.Entity, change.Owner, change.Field, beganAtUtc);
        return new IndexFact(
            change.Subject, change.Field.Key, change.Before with { Label = label, RefersToNameId = change.Before.RefersToNameId ?? said?.FirstOnNameId },
            made.DateIn(days), IndexFactKinds.First, IndexFactSaidBy.Default,
            new IndexFactRecording(made.AtUtc, made.ByUserId, made.ByAgencyId, ShownFromUtc: made.AtUtc),
            (change.SourceBefore is null ? IndexFactOrigin.Edit : IndexFactOrigin.Report)
                .Repeating(change.Origin.Undoes ? change.Origin.MergeId : said?.MergeId, said?.ProposalId), change.SourceBefore);
    }

    private static IndexFactMaking Made(object of, Name? owner, IndexFactField field, DateTime beganAtUtc) =>
        of is NameProfileItem item ? IndexFactMaking.Of(item, owner, beganAtUtc) : IndexFactMaking.Of(owner!, field, beganAtUtc);

    /// <summary>Which fields of the changed records and detail rows have a fact already, and the newest day one has.</summary>
    private static async Task<Dictionary<(Guid Of, string Field), DateOnly?>> HeldAsync(
        AppDbContext db, List<Change> changes, CancellationToken cancellationToken)
    {
        var records = changes.Where(c => c.Subject.ItemId is null).Select(c => c.Subject.Id).Distinct().ToList();
        var items = changes.Select(c => c.Subject.ItemId).OfType<Guid>().Distinct().ToList();
        // Each by its own index: a name's fields and its details' are rarely changed in one save.
        var held = new Dictionary<(Guid, string), DateOnly?>();
        if (records.Count > 0)
            foreach (var f in await db.IndexFacts.IgnoreQueryFilters().Where(f => records.Contains(f.SubjectId) && f.ItemId == null)
                         .GroupBy(f => new { f.SubjectId, f.Field }).Select(g => new { g.Key.SubjectId, g.Key.Field, Newest = g.Max(f => f.LatestOn) }).ToListAsync(cancellationToken))
                held[(f.SubjectId, f.Field)] = f.Newest;
        if (items.Count > 0)
            foreach (var f in await db.IndexFacts.IgnoreQueryFilters().Where(f => f.ItemId != null && items.Contains(f.ItemId.Value))
                         .GroupBy(f => new { ItemId = f.ItemId!.Value, f.Field }).Select(g => new { g.Key.ItemId, g.Key.Field, Newest = g.Max(f => f.LatestOn) }).ToListAsync(cancellationToken))
                held[(f.ItemId, f.Field)] = f.Newest;
        return held;
    }

    /// <summary>The words of every picklist item and location the changes name, before and after.</summary>
    private static async Task<IReadOnlyDictionary<Guid, string>> WordsAsync(AppDbContext db, List<Change> changes, CancellationToken cancellationToken)
    {
        List<Guid> Named(IndexFactPartKind kind) => changes
            .SelectMany(c => c.Field.Parts.Where(p => p.Kind == kind).Select(p => c.Entry.Property(p.Property)))
            .SelectMany(p => new[] { p.OriginalValue, p.CurrentValue }).OfType<Guid>()
            .Concat(changes.Where(c => c.Given is not null && c.Field.Parts[0].Kind == kind).Select(c => Guid.Parse(c.Given!.Value))).Distinct().ToList();

        // A location this save makes, or changes, is read from here: it is not stored yet.
        var atHand = db.ChangeTracker.Entries<Location>().ToDictionary(e => e.Entity.Id, e => e.Entity);
        var places = Named(IndexFactPartKind.Place);
        var words = await IndexFactWords.ReadAsync(
            db, changes.Select(c => c.Subject.JurisdictionId).Distinct().ToList(), Named(IndexFactPartKind.Picklist), places.Where(id => !atHand.ContainsKey(id)).ToList(), cancellationToken);
        foreach (var id in places)
            if (atHand.TryGetValue(id, out var location) && IndexFactWords.Of(location) is { } text)
                words[id] = text;
        return words;
    }

    private static Task<IndexFactDays> DaysAsync(
        AppDbContext db, List<Change> changes, IndexFactsTaken taken, Guid? agencyId, CancellationToken cancellationToken) =>
        IndexFactDays.ReadAsync(
            db, changes.Select(c => c.Owner?.AgencyId).Concat(changes.Select(c => (c.Entry.Entity as NameOrganizationContact)?.RecordedByAgencyId))
                .Concat(taken.Agencies).Append(agencyId), cancellationToken);
}
