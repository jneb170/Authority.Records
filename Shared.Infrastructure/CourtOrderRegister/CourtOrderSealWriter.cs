using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// What a seal writes beside the mark (roadmap 1.20 PR 7b-1b; 3.3 D18, B7, B15 d), each directly, so that no event, no audit change row and no review
/// freeze of a record tells of it (D31, B15 c): the own fields of the names on the record that a custodian decided to empty, the description of a name that
/// a sealed record gave, and the locks. The caller holds the records and the names, writes the read models again, and saves.
/// </summary>
internal sealed class CourtOrderSealWriter(AppDbContext db, CourtOrderTables tables)
{
    private static readonly string[] Lock = [nameof(Name.LockedByUserId), nameof(Name.LockedAtUtc)];

    /// <summary>Whether any of the fields holds something now, or has a past value to close.</summary>
    public async Task<bool> HoldsAnyAsync(IReadOnlyCollection<CourtOrderNameFieldToClear> fields, CancellationToken cancellationToken)
    {
        var table = tables["Names"];
        var all = CourtOrders.NameFields;
        return (await tables.SelectAsync(table, "Id", fields.Select(f => f.NameId).Distinct().ToList(), all.Select(table.Column).ToList(), cancellationToken))
            .Exists(row => fields.Any(f => f.NameId == CourtOrderTables.ToGuid(row[0])
                                           && row[table.KeyColumns.Count + all.ToList().IndexOf(f.Field)] is string { Length: > 0 }))
            || await CourtOrderPastValues.HasAnyAsync(db, fields.Select(f => new CourtOrderFieldToClose(f.LineId, f.NameId, f.Field, Held: null)).ToList(), cancellationToken);
    }

    /// <summary>
    /// Empties each field that holds something, and gives the name another version, so that a form read before it is refused when it saves. And closes what the
    /// field held before in the name's history (roadmap 1.29, D16), which no form shows: where that is all there was, the name is as it was.
    /// </summary>
    /// <returns>
    /// What each held, for every line that said to empty it: the line keeps it for a lift. Null where it held nothing and only past values were closed.
    /// </returns>
    public async Task<List<(Guid LineId, Guid NameId, string Field, string? Value)>> ClearNameFieldsAsync(
        IReadOnlyCollection<CourtOrderNameFieldToClear> clear, CancellationToken cancellationToken)
    {
        var done = new List<(Guid LineId, Guid NameId, string Field, string? Value)>();
        if (clear.Count == 0)
            return done;
        var table = tables["Names"];
        var fields = CourtOrders.NameFields;
        foreach (var row in await tables.SelectAsync(
                     table, "Id", clear.Select(c => c.NameId).Distinct().ToList(), fields.Select(table.Column).ToList(), cancellationToken, forUpdate: true))
        {
            var id = CourtOrderTables.ToGuid(row[0]);
            var set = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < fields.Count; i++)
            {
                var wanted = clear.Where(c => c.NameId == id && c.Field == fields[i]).ToList();
                if (wanted.Count == 0 || row[table.KeyColumns.Count + i] is not string { Length: > 0 } value)
                    continue;
                set[table.Column(fields[i])] = null;
                done.AddRange(wanted.Select(c => (c.LineId, id, fields[i], value)));
            }
            if (set.Count == 0)
                continue;
            set[table.Column(nameof(Name.ContentVersion))] = Guid.NewGuid();
            await tables.UpdateAsync(table, id, set, cancellationToken);
        }

        var held = done.DistinctBy(d => (d.NameId, d.Field)).ToDictionary(d => (d.NameId, d.Field), d => d.Value);
        var closed = await CourtOrderPastValues.CloseAsync(
            db, clear.Select(c => new CourtOrderFieldToClose(c.LineId, c.NameId, c.Field, held.GetValueOrDefault((c.NameId, c.Field)))).ToList(), cancellationToken);
        done.AddRange(clear.Where(c => closed.Contains((c.NameId, c.Field)) && !held.ContainsKey((c.NameId, c.Field)))
            .Select(c => (c.LineId, c.NameId, c.Field, (string?)null)).Distinct());
        return done;
    }

    /// <summary>
    /// A name shows the height, weight, hair, eyes and skin tone of the newest description that no sealed record gave. Where a record sealed now gave the one
    /// it shows, also under a newer one of a record that was sealed before, the name shows the newest that is left, or nothing where there is none. The
    /// descriptions themselves stay, each closed with the record it came from, so a lift can set the name from them again.
    /// </summary>
    /// <param name="names">The names on the records that are sealed, and those the records described that are not on them any more.</param>
    /// <param name="sealedNow">The records that carry the seal as of this transaction: their marks are not saved yet.</param>
    /// <returns>The names whose own fields changed.</returns>
    public async Task<List<Guid>> SetDescriptionsAsync(IReadOnlyCollection<Guid> names, IReadOnlySet<Guid> sealedNow, CancellationToken cancellationToken)
    {
        var changed = new List<Guid>();
        if (names.Count == 0 || sealedNow.Count == 0)
            return changed;
        var ids = names.ToList();
        var history = await db.Set<Name>().IgnoreQueryFilters().AsNoTracking().Where(n => ids.Contains(n.Id)).SelectMany(n => n.DescriptorHistory)
            .ToListAsync(cancellationToken);
        var sources = history.Select(e => e.SourceOwnerId).OfType<Guid>().Distinct().ToList();
        var closed = await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => sources.Contains(r.RecordId) && (r.Restrictions & (int)RecordRestrictions.Sealed) != 0).Select(r => r.RecordId).ToHashSetAsync(cancellationToken);
        // What was closed before this order: the name shows nothing of it already.
        closed.ExceptWith(sealedNow);

        var table = tables["Names"];
        foreach (var of in history.GroupBy(e => e.SubjectId).OrderBy(g => g.Key))
        {
            var entries = of.Where(e => !From(e, closed)).OrderBy(e => e.EffectiveDate).ThenBy(e => e.RecordedAtUtc).ToList();
            // The last of these is what the name shows: only where a record sealed now gave it does the name show something of one.
            if (entries.Count == 0 || !From(entries[^1], sealedNow))
                continue;
            var open = entries.LastOrDefault(e => !From(e, sealedNow))?.Descriptors;
            var set = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [table.Column(nameof(Name.HeightInches))] = open?.HeightInches,
                [table.Column(nameof(Name.WeightLbs))] = open?.WeightLbs,
                [table.Column(nameof(Name.HairColorId))] = open?.HairColorId,
                [table.Column(nameof(Name.EyeColorId))] = open?.EyeColorId,
                [table.Column(nameof(Name.SkinToneId))] = open?.SkinToneId,
                [table.Column(nameof(Name.ContentVersion))] = Guid.NewGuid(),
            };
            await tables.UpdateAsync(table, of.Key, set, cancellationToken);
            changed.Add(of.Key);
        }
        return changed;

        static bool From(NameDescriptorEntry entry, IReadOnlySet<Guid> records) => entry.SourceOwnerId is { } source && records.Contains(source);
    }

    /// <summary>
    /// Puts back what a lifted order kept, on each name whose field holds nothing now (B7): a value recorded since is the later one, and stays. A name
    /// record that is gone since took what was kept of it along.
    /// </summary>
    /// <returns>The names that got something back.</returns>
    public async Task<List<Guid>> PutBackNameFieldsAsync(IReadOnlyCollection<CourtOrderKeptNameField> kept, CancellationToken cancellationToken)
    {
        var changed = new List<Guid>();
        if (kept.Count == 0)
            return changed;
        var table = tables["Names"];
        var fields = CourtOrders.NameFields;
        foreach (var row in await tables.SelectAsync(
                     table, "Id", kept.Select(k => k.NameId).Distinct().ToList(), fields.Select(table.Column).ToList(), cancellationToken, forUpdate: true))
        {
            var id = CourtOrderTables.ToGuid(row[0]);
            var set = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < fields.Count; i++)
                if (row[table.KeyColumns.Count + i] is not string { Length: > 0 }
                    && kept.FirstOrDefault(k => k.NameId == id && k.Field == fields[i]) is { Value.Length: > 0 } was)
                    set[table.Column(fields[i])] = was.Value;
            if (set.Count == 0)
                continue;
            set[table.Column(nameof(Name.ContentVersion))] = Guid.NewGuid();
            await tables.UpdateAsync(table, id, set, cancellationToken);
            changed.Add(id);
        }
        return changed;
    }

    /// <summary>
    /// After a lift, a name shows the newest description that no record still sealed gave: where a record whose seal came off now gave that one, the name
    /// takes it, and otherwise it is left as it is. A record that another order still seals gives the name nothing (B11), and neither does one that was
    /// sealed by another order all along.
    /// </summary>
    /// <param name="names">The names on the records of the lifted order, and those the records described that are not on them any more.</param>
    /// <param name="unsealedNow">The records whose seal came off in this transaction: their marks are not saved yet.</param>
    /// <returns>The names whose own fields changed.</returns>
    public async Task<List<Guid>> SetDescriptionsAfterLiftAsync(IReadOnlyCollection<Guid> names, IReadOnlySet<Guid> unsealedNow, CancellationToken cancellationToken)
    {
        var changed = new List<Guid>();
        if (names.Count == 0 || unsealedNow.Count == 0)
            return changed;
        var ids = names.ToList();
        var history = await db.Set<Name>().IgnoreQueryFilters().AsNoTracking().Where(n => ids.Contains(n.Id)).SelectMany(n => n.DescriptorHistory)
            .ToListAsync(cancellationToken);
        var sources = history.Select(e => e.SourceOwnerId).OfType<Guid>().Distinct().ToList();
        var closed = await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => sources.Contains(r.RecordId) && (r.Restrictions & (int)RecordRestrictions.Sealed) != 0).Select(r => r.RecordId).ToHashSetAsync(cancellationToken);
        // What the database still says is sealed, less what this lift opens.
        closed.ExceptWith(unsealedNow);

        var table = tables["Names"];
        foreach (var of in history.GroupBy(e => e.SubjectId).OrderBy(g => g.Key))
        {
            var newest = of.Where(e => !From(e, closed)).OrderBy(e => e.EffectiveDate).ThenBy(e => e.RecordedAtUtc).LastOrDefault();
            // Only where a record opened now gave the newest there is: anything else the name shows already.
            if (newest is null || !From(newest, unsealedNow))
                continue;
            var open = newest.Descriptors;
            var set = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [table.Column(nameof(Name.HeightInches))] = open.HeightInches,
                [table.Column(nameof(Name.WeightLbs))] = open.WeightLbs,
                [table.Column(nameof(Name.HairColorId))] = open.HairColorId,
                [table.Column(nameof(Name.EyeColorId))] = open.EyeColorId,
                [table.Column(nameof(Name.SkinToneId))] = open.SkinToneId,
                [table.Column(nameof(Name.ContentVersion))] = Guid.NewGuid(),
            };
            await tables.UpdateAsync(table, of.Key, set, cancellationToken);
            changed.Add(of.Key);
        }
        return changed;

        static bool From(NameDescriptorEntry entry, IReadOnlySet<Guid> records) => entry.SourceOwnerId is { } source && records.Contains(source);
    }

    /// <summary>
    /// Ends the lock on each sealed record that somebody other than a custodian of records holds (B15 d): they could not open it any more, and nobody else
    /// could until it ran out.
    /// </summary>
    /// <returns>The records whose lock was ended.</returns>
    public async Task<List<(string RecordType, Guid RecordId)>> EndLocksAsync(
        IReadOnlyCollection<(string RecordType, Guid RecordId)> records, IReadOnlyCollection<Guid> custodians, CancellationToken cancellationToken)
    {
        var ended = new List<(string, Guid)>();
        foreach (var group in records.GroupBy(r => r.RecordType).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var table = tables[CourtOrderMarking.TableOf(group.Key)];
            if (Lock.Any(c => table.Columns(c).Count == 0))
                continue; // a case is not locked
            foreach (var row in await tables.SelectAsync(
                         table, "Id", group.Select(r => r.RecordId).Distinct().ToList(), [table.Column(Lock[0])], cancellationToken))
            {
                if (row[table.KeyColumns.Count] is not { } holder || custodians.Contains(CourtOrderTables.ToGuid(holder)))
                    continue;
                var id = CourtOrderTables.ToGuid(row[0]);
                await tables.UpdateAsync(table, id, Lock.ToDictionary(table.Column, _ => (object?)null, StringComparer.Ordinal), cancellationToken);
                ended.Add((group.Key, id));
            }
        }
        return ended;
    }

    /// <summary>
    /// Ends whatever lock is held on a name whose own fields the seal changed: its holder has a form that shows what was emptied, and would save it back.
    /// </summary>
    public async Task EndNameLocksAsync(IReadOnlyCollection<Guid> names, CancellationToken cancellationToken)
    {
        var table = tables["Names"];
        foreach (var id in names.Distinct().Order())
            await tables.UpdateAsync(table, id, Lock.ToDictionary(table.Column, _ => (object?)null, StringComparer.Ordinal), cancellationToken);
    }
}
