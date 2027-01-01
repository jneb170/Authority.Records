using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Records.Application.Configurations.Settings;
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
/// </summary>
internal static class IndexFactCapture
{
    /// <param name="Before">What the field held when it was read.</param>
    /// <param name="Source">The report a detail row says it came from, before and now.</param>
    private sealed record Change(
        EntityEntry Entry, IndexFactField Field, Name? Owner, IndexFactSubject Subject, IndexFactValue Before, IndexFactValue After,
        IndexFactOrigin Origin, SourceReport? SourceBefore, SourceReport? Source)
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

        var changes = Changes(db);
        if (changes.Count == 0)
            return;

        var now = DateTime.UtcNow;
        var held = await HeldAsync(db, changes, cancellationToken);
        bool NeedsFirst(Change change) => !change.Before.IsBlank && !held.ContainsKey(change.Key);
        // No row: no record here is older than the store.
        var beganAtUtc = changes.Exists(NeedsFirst)
            ? await db.IndexFactStates.AsNoTracking().Select(s => (DateTime?)s.BeganAtUtc).SingleOrDefaultAsync(cancellationToken) ?? DateTime.MinValue : default;
        var days = await DaysAsync(db, changes, agencyId, cancellationToken);
        var words = await WordsAsync(db, changes, cancellationToken);
        foreach (var change in changes)
        {
            var (entry, field, owner, subject) = (change.Entry, change.Field, change.Owner, change.Subject);
            var newest = held.GetValueOrDefault(change.Key);
            if (NeedsFirst(change))
            {
                var first = First(change, beganAtUtc, days, field.LabelOf(name => entry.Property(name).OriginalValue, words));
                written.Add(first);
                newest = first.LatestOn;
            }
            // Agencies in two zones share the record: a change dated before what it replaces would leave the history saying that the old value is the current one.
            var today = days.Of(subject.JurisdictionId, agencyId ?? owner?.AgencyId, now);
            var day = newest > today ? newest.Value : today;
            var after = change.After with { Label = field.LabelOf(name => entry.Property(name).CurrentValue, words) };
            var kind = KindOf(change);
            written.Add(new IndexFact(
                subject, field.Key, after, IndexFactDate.RecordedOn(day),
                kind, kind == IndexFactKinds.Changed && field.Identity ? IndexFactSaidBy.Nobody : IndexFactSaidBy.Default,
                new IndexFactRecording(now, userId, agencyId, ShownFromUtc: now), change.Origin, change.Source));
        }
        db.AddRange(written);
    }

    /// <summary>What this save changes of the fields of the catalog.</summary>
    private static List<Change> Changes(AppDbContext db)
    {
        var changed = db.ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Modified && IndexFactCatalog.Of(e.Metadata.ClrType).Count > 0).ToList();
        if (changed.Count == 0)
            return [];

        var names = db.ChangeTracker.Entries<Name>().ToDictionary(e => e.Entity.Id, e => e.Entity);
        var changes = new List<Change>();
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
                if (field.KeptIn is not null)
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

    private static SourceReport? SourceOf(EntityEntry item, Func<PropertyEntry, object?> read) =>
        read(item.Property(nameof(NameProfileItem.SourceOwnerType))) is string type && read(item.Property(nameof(NameProfileItem.SourceOwnerId))) is Guid id
            ? new SourceReport(type, id) : null;

    private static string KindOf(Change change) =>
        change.After.IsBlank ? IndexFactKinds.Emptied
        : change.Before == change.After ? IndexFactKinds.SeenAgain
        : change.Origin is { Code: IndexFactOrigins.Merge, Undoes: true } ? IndexFactKinds.Unmerged
        : change.Origin.Code == IndexFactOrigins.Merge ? IndexFactKinds.Merged
        : change.Before.IsBlank ? IndexFactKinds.Filled
        : IndexFactKinds.Changed;

    /// <summary>
    /// What the record said before its first fact of the field (D5): since the record was made, by whoever made it. Where the record is older than the
    /// store it may have said something else before that, which nobody kept: then since the store began at the latest, and nobody is named for it.
    /// </summary>
    private static IndexFact First(Change change, DateTime beganAtUtc, Days days, string? label)
    {
        var item = change.Entry.Entity as NameProfileItem;
        var (madeAtUtc, madeBy) = item is null ? (change.Owner!.CreatedAt, change.Owner.CreatedBy) : (item.RecordedAtUtc, item.RecordedByUserId);
        var agencyId = (item as NameOrganizationContact)?.RecordedByAgencyId ?? (item is null ? change.Owner!.AgencyId : (Guid?)null);
        var older = madeAtUtc < beganAtUtc;
        var atUtc = older ? beganAtUtc : madeAtUtc;
        // Whoever typed it (D5): the recording agency where the row keeps it, else the record's own, which for an email or an alias nothing better tells.
        var day = days.Of(change.Subject.JurisdictionId, agencyId ?? change.Owner?.AgencyId, atUtc);
        return new IndexFact(
            change.Subject, change.Field.Key, change.Before with { Label = label },
            older ? IndexFactDate.RecordedOnOrBefore(day) : IndexFactDate.RecordedOn(day),
            IndexFactKinds.First, IndexFactSaidBy.Default,
            new IndexFactRecording(atUtc, older || madeBy == Guid.Empty ? null : madeBy, older ? null : agencyId, ShownFromUtc: atUtc),
            change.SourceBefore is null ? IndexFactOrigin.Edit : IndexFactOrigin.Report, change.SourceBefore);
    }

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
            .SelectMany(p => new[] { p.OriginalValue, p.CurrentValue }).OfType<Guid>().Distinct().ToList();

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

    private static async Task<Days> DaysAsync(AppDbContext db, List<Change> changes, Guid? agencyId, CancellationToken cancellationToken)
    {
        var agencies = changes.Select(c => c.Owner?.AgencyId)
            .Concat(changes.Select(c => (c.Entry.Entity as NameOrganizationContact)?.RecordedByAgencyId)).Append(agencyId)
            .OfType<Guid>().Where(id => id != Guid.Empty).Distinct().ToList();
        return new Days(await AgencySettings.ReadAgenciesAsync(db, agencies, [ConfigurationKeys.TimeZoneId], anyJurisdiction: true, cancellationToken), agencies);
    }

    /// <summary>The agencies' own days (D6): never UTC's, which is the day after for hours of every evening.</summary>
    private sealed class Days(AgencySettingsByAgency settings, IReadOnlyCollection<Guid> read)
    {
        public DateOnly Of(Guid jurisdictionId, Guid? agencyId, DateTime utc)
        {
            var zone = agencyId is { } id && read.Contains(id)
                ? settings.For(jurisdictionId, id).Effective(ConfigurationKeys.TimeZoneId) : null;
            return DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(utc, AgencyTimeZone.FromConfigValue(zone)));
        }
    }
}
