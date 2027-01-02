using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <summary>The facts that hold what a merge gave, and what a name says again without them once the merge is undone (roadmap 1.29, D13).</summary>
public static class NameMergeFacts
{
    /// <summary>
    /// The survivor's facts that hold something the merge gave: its own; and since the merge, any that holds one of the values in a field the merge took,
    /// so an edit that typed something beside it, and another merge that took the other part, are found as well. Asked before the undoing has written what
    /// it puts back, which names the merge too. Not what a report gave the survivor itself since: that is the report's, whatever the merge had said before.
    /// </summary>
    /// <param name="given">What the merge gave, by property (<see cref="NameValueOrigins.GivenBy"/>).</param>
    public static bool Holds(IndexFact fact, NameMerge merge, IReadOnlyDictionary<string, string> given)
    {
        ArgumentNullException.ThrowIfNull(fact);
        ArgumentNullException.ThrowIfNull(merge);
        ArgumentNullException.ThrowIfNull(given);
        return fact.MergeId == merge.Id || fact.SubjectId == merge.SurvivorNameId && fact.ItemId is null && fact.RecordedAtUtc >= merge.MergedAtUtc
            && fact.Origin != IndexFactOrigins.Report
            && IndexFactCatalog.Find(fact.SubjectType, fact.Field) is { } field
            && field.PartsOf(fact.Value, fact.Text).Any(p => given.GetValueOrDefault(p.Key) == p.Value);
    }

    /// <summary>
    /// The start and the end that a merge gave a contact row it kept once (<see cref="NameMergeEntryKinds.KeptContact"/>), by the property, as a fact writes them: what an edit of
    /// the row repeats beside what was typed. Not that it took one off.
    /// </summary>
    public static IReadOnlyDictionary<string, string> GivenToContact(string? previous, string? merged)
    {
        var (was, now) = ((previous ?? string.Empty).Split('|'), (merged ?? string.Empty).Split('|'));
        return new[] { (Property: nameof(NameOrganizationContact.FromDate), At: 0), (Property: nameof(NameOrganizationContact.ToDate), At: 2) }
            .Where(x => now.ElementAtOrDefault(x.At) is { Length: > 0 } day && day != was.ElementAtOrDefault(x.At)).ToDictionary(x => x.Property, x => now[x.At], StringComparer.Ordinal);
    }

    /// <summary>The merges in force that gave one of these contact rows a start or an end, the newest first, whichever record the row has come to since.</summary>
    /// <param name="rows">Each with the record it is on.</param>
    public static async Task<IReadOnlyList<(Guid Row, Guid MergeId, IReadOnlyDictionary<string, string> Gave)>> GivenToContactsAsync(
        IApplicationDbContext db, IReadOnlyCollection<IndexFactSubject> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(rows);

        var given = new List<(DateTime AtUtc, Guid Row, Guid MergeId, IReadOnlyDictionary<string, string> Gave)>();
        var (jurisdictions, ids) = (rows.Select(r => r.JurisdictionId).Distinct().ToList(), rows.Select(r => r.ItemId).ToList());
        var seen = rows.Select(r => r.Id).ToHashSet();
        var into = seen.ToList();
        for (var depth = 0; depth < 20 && into.Count > 0; depth++)
        {
            var found = await db.NameMerges.IgnoreQueryFilters([QueryFilterNames.Jurisdiction]).AsNoTracking()
                .Where(m => jurisdictions.Contains(m.JurisdictionId) && into.Contains(m.SurvivorNameId) && m.UnmergedAtUtc == null)
                .Select(m => new
                {
                    m.Id, m.RetiredNameId, m.MergedAtUtc,
                    Kept = m.Entries.Where(e => e.Kind == NameMergeEntryKinds.KeptContact && ids.Contains(e.ItemId)).Select(e => new { e.ItemId, e.PreviousValue, e.MergedValue }).ToList(),
                }).ToListAsync(cancellationToken);
            given.AddRange(found.SelectMany(m => m.Kept.Select(e => (m.MergedAtUtc, e.ItemId!.Value, m.Id, GivenToContact(e.PreviousValue, e.MergedValue)))));
            into = found.Select(m => m.RetiredNameId).Where(seen.Add).ToList();
        }
        return [.. given.OrderByDescending(g => g.AtUtc).Select(g => (g.Row, g.MergeId, g.Gave))];
    }

    /// <summary>
    /// What the survivor's fields say again, by their property, where its history says something else than the merge noted down: the newest fact that is
    /// open without the merge, and nothing where none is left, as the value from before may have been removed, sealed or closed since. A field whose merge the
    /// store never saw, being younger, falls back on what the merge noted down; so does a last name, without which there is no record.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string?>> ShownAgainAsync(
        IApplicationDbContext db, NameMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);

        var again = new Dictionary<string, string?>(StringComparer.Ordinal);
        var entries = merge.EntriesOf(NameMergeEntryKinds.Field)
            .Select(e => (Key: e.FieldKey!, Field: NameValueOrigins.FieldOf(e.FieldKey), Noted: e.PreviousValue)).Where(e => e.Field is not null).ToList();
        if (entries.Count == 0)
            return again;

        var keys = entries.Select(e => e.Field!.Key).Distinct().ToList();
        var facts = await db.IndexFacts.AsNoTracking()
            .Where(f => f.SubjectId == merge.SurvivorNameId && f.ItemId == null && keys.Contains(f.Field)).ToListAsync(cancellationToken);
        var given = NameValueOrigins.GivenBy(merge);
        var sealedReports = await IndexFactOrder.SealedReportsAsync(db, facts, cancellationToken);
        var days = await IndexFactDays.ReadAsync(db, facts.Select(f => f.RecordedByAgencyId), cancellationToken);
        foreach (var (key, field, noted) in entries)
        {
            var of = facts.Where(f => f.Field == field!.Key).ToList();
            var newest = IndexFactOrder.ByWhatTheRecordShows(
                of.Where(f => !Holds(f, merge, given) && IndexFactOrder.IsOpen(f, sealedReports)), days).LastOrDefault();
            if (newest is null && !of.Exists(f => f.MergeId == merge.Id && f.Origin == IndexFactOrigins.Merge))
                continue;
            var value = newest is null ? null : field!.PartsOf(newest.Value, newest.Text).GetValueOrDefault(key);
            if (value != NameValueOrigins.AsFact(key, noted) && (value is not null || key != nameof(Name.LastOrBusinessName)))
                again[key] = value;
        }
        return again;
    }
}
