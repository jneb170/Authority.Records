using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Keeps <see cref="JuvenileOnlyNameRecord"/> current inside the save that changes it (roadmap 1.3, D15, PR 4c fourth part):
/// the names of the shared index every live record of which is closed to somebody, each with the records it is on. Run by
/// <see cref="RecordRestrictionStamper"/> after it has stamped the save's records, in the same transaction, from the same
/// facts, so a name is never committed visible when it should be hidden.
/// </summary>
/// <remarks>
/// <para>
/// Roadmap 1.20 (3.3 D18) widened the rule from Juvenile to every restriction, so the table, which keeps its name, holds each name
/// that is on at least one live record and that every live record it is on closes: as a juvenile subject of it, or because the
/// record carries a mark of its own (Sealed, Sensitive, Internal, held for a court order, nondisclosure), which closes everybody
/// on it. Whether a mark closes the name to a given reader is the reader's test (<see cref="RecordAccess.NameClosingRestrictions"/>).
/// </para>
/// <para>
/// A name is juvenile-only when it is on at least one incident, arrest, citation or field contact as a juvenile subject (its own part made
/// the record Juvenile: a person in a restricting role, a NIBRS offender, the arrestee or defendant, or the arrestee of an
/// arrest linked to the incident, under the juvenile age on the conduct date), and on every record it is on that is not
/// deleted, it is such a subject. A name that is also a victim (a person on the report or a NIBRS victim), a witness or an
/// adult subject on a live record is not. A deleted record never opens a name, and a deleted record where the name is a
/// juvenile subject still counts as one. A place on a record is anything on it that names the person from the index: a
/// person on the report or the field contact (roadmap 1.17, D18), the arrestee or defendant, a NIBRS offender or victim, a property item's owner, a vehicle's
/// driver or owner, a case filing's defendant (on the case's incident). Records of every agency count: the index is shared
/// (D29). Protection orders, warrants and the vehicle index name people too, but carry their own copy of the person and
/// their own rules; they make no name visible or hidden here.
/// </para>
/// <para>
/// A name that only a disposed field contact closed stays closed (roadmap 1.17, D20), or destroying a child's contact would show the child's
/// name to everybody: it carries a mark of its own (<see cref="RestrictedRecord.NameStillClosed"/>), which counts here as a deleted record that
/// closes it does, until a live record opens the name.
/// </para>
/// <para>
/// A name retired by a merge follows the name it was merged into (the end of its chain), with that name's records, so a
/// retired entry of a juvenile is hidden with the entry that took its place, and is seen by whoever sees that one.
/// </para>
/// <para>
/// It reads past every query filter (it decides, it never shows). On PostgreSQL it holds a transaction-scoped advisory lock
/// per name (or the table for a large save), taken after the records' locks, so two saves that change one name's records at
/// once are worked out one after the other and the second reads what the first committed.
/// </para>
/// </remarks>
internal static class JuvenileOnlyNames
{
    /// <summary>The key space of the names' advisory locks, beside the records' (<see cref="RecordRestrictionStamper.StampLockSpace"/>).</summary>
    private const int NameLockSpace = RecordRestrictionStamper.StampLockSpace + 1;

    /// <summary>The longest chain of merges followed (A into B, B into C ...), as <c>ActiveNames</c> follows it.</summary>
    private const int MaxChain = 10;

    private sealed record Appearance(Guid NameId, string RecordType, Guid RecordId);

    /// <summary>Works out again, and adds to the pending save, the rows of every name the save may concern.</summary>
    public static async Task StampAsync(
        AppDbContext db,
        RecordRestrictionStamper.Touched touched,
        RecordRestrictionStamper.FactsCache facts,
        DateTime now,
        CancellationToken cancellationToken)
    {
        // The names concerned: those the save linked, unlinked, moved or changed, every name on a record it touched itself,
        // and every name with a row for one of those records (a place the save took away). The other records of a name it
        // changed are read below, for that name, but their other names are not concerned (Touched.SeedRecords). A mark the save wrote
        // on a record itself concerns every name on it (Touched.Marked).
        var records = touched.SeedRecords.Union(touched.Marked).ToList();
        var seeds = new HashSet<Guid>(touched.NameIds);
        seeds.UnionWith(touched.Names);
        if (records.Count > 0)
            seeds.UnionWith(await NamesOnAsync(db, records, cancellationToken));
        seeds.Remove(Guid.Empty);
        if (seeds.Count == 0)
            return;

        // Lock, then read the families again: a merge committed before the lock may have moved a name into another's.
        var locked = new HashSet<Guid>();
        var families = await FamiliesAsync(db, seeds, cancellationToken);
        await LockAsync(db, families.Values.SelectMany(f => f).Concat(seeds), locked, cancellationToken);
        families = await FamiliesAsync(db, seeds, cancellationToken);
        await LockAsync(db, families.Values.SelectMany(f => f), locked, cancellationToken);

        var survivorOf = new Dictionary<Guid, Guid>();
        foreach (var (survivor, members) in families)
            foreach (var member in members)
                survivorOf[member] = survivor;
        var everyMember = survivorOf.Keys.ToList();

        var appearances = await AppearancesAsync(db, everyMember, cancellationToken);
        var factsOf = new Dictionary<Guid, RecordRestrictionStamper.RecordFacts>();
        foreach (var byType in appearances.GroupBy(a => a.RecordType))
            foreach (var (id, f) in await facts.GetAsync(byType.Key, byType.Select(a => a.RecordId).Distinct().ToList(), cancellationToken))
                factsOf[id] = f;
        var appearancesOf = appearances
            .Where(a => factsOf.ContainsKey(a.RecordId))
            .ToLookup(a => survivorOf[a.NameId]);

        var marked = await MarkedAsync(db, factsOf.Keys.ToList(), cancellationToken);
        // The marks of the names themselves: closed by what is gone, or held for a court order, which is no concern of this rule.
        var ownMarks = await db.Set<RestrictedRecord>().IgnoreQueryFilters()
            .Where(r => everyMember.Contains(r.RecordId)).ToDictionaryAsync(r => r.RecordId, cancellationToken);

        var stored = (await db.Set<JuvenileOnlyNameRecord>()
                .Where(j => everyMember.Contains(j.NameId))
                .ToListAsync(cancellationToken))
            .ToLookup(j => j.NameId);

        foreach (var (survivor, members) in families)
        {
            var family = members.ToHashSet();
            var on = appearancesOf[survivor].Select(a => (a.RecordType, a.RecordId)).Distinct().ToList();
            bool JuvenileSubjectOf(Guid recordId) => factsOf[recordId].JuvenileSubjects.Overlaps(family);
            // A deleted record never opens a name; one that marks it as closed still counts, as a deleted juvenile's does.
            bool ClosedBy(Guid recordId) => JuvenileSubjectOf(recordId) || marked.Contains(recordId);
            var opened = on.Any(r => !ClosedBy(r.RecordId) && !factsOf[r.RecordId].IsDeleted);
            var byRecord = on.Any(r => ClosedBy(r.RecordId));
            var byItself = MarkThemselves(db, touched, ownMarks, family, opened, byRecord, now);

            List<JuvenileOnlyNameRecord> Wanted(Guid member) => opened || (!byRecord && byItself.Count == 0) ? [] :
            [
                .. on.Select(r => new JuvenileOnlyNameRecord(member, r.RecordId, r.RecordType,
                    factsOf[r.RecordId].JurisdictionId, factsOf[r.RecordId].AgencyId, factsOf[r.RecordId].IsDeleted, now)),
                .. byItself.Select(m => new JuvenileOnlyNameRecord(member, m.RecordId, m.RecordType, m.JurisdictionId, m.AgencyId, recordDeleted: true, now)),
            ];

            foreach (var member in family)
            {
                var have = stored[member].ToDictionary(j => j.RecordId);
                var wanted = Wanted(member);
                var keep = wanted.Select(w => w.RecordId).ToHashSet();
                foreach (var row in have.Values.Where(h => !keep.Contains(h.RecordId)))
                    db.Set<JuvenileOnlyNameRecord>().Remove(row);
                foreach (var row in wanted)
                    if (have.TryGetValue(row.RecordId, out var there))
                        there.SetRecordDeleted(row.RecordDeleted, now);
                    else
                        db.Set<JuvenileOnlyNameRecord>().Add(row);
            }
        }
    }

    /// <summary>
    /// The marks by which names of <paramref name="family"/> stay closed by themselves, once the record that closed them is disposed of
    /// (<see cref="RecordRestrictionStamper.Touched.ClosedByDisposed"/>): kept while no live record opens the name, and taken off by one that does.
    /// A name that another of its records closes needs none.
    /// </summary>
    private static List<RestrictedRecord> MarkThemselves(
        AppDbContext db, RecordRestrictionStamper.Touched touched, Dictionary<Guid, RestrictedRecord> ownMarks, HashSet<Guid> family,
        bool opened, bool byRecord, DateTime now)
    {
        const RecordRestrictions held = RecordRestrictions.HeldForCourtOrder;
        var marks = new List<RestrictedRecord>();
        foreach (var member in family)
        {
            var mark = ownMarks.GetValueOrDefault(member);
            if (opened)
            {
                if (mark is not null && (mark.Flags & ~held) != RecordRestrictions.None)
                {
                    mark.Set(mark.Flags & held, now);
                    if (mark.Flags == RecordRestrictions.None)
                        db.Set<RestrictedRecord>().Remove(mark);
                }
                continue;
            }
            if (!byRecord && touched.ClosedByDisposed.TryGetValue(member, out var by))
            {
                if (mark is null)
                    db.Set<RestrictedRecord>().Add(mark = RestrictedRecord.NameStillClosed(member, by.JurisdictionId, by.AgencyId, by.Restrictions, now));
                else
                    mark.Set(mark.Flags | by.Restrictions, now);
            }
            if (mark is not null && (mark.Flags & ~held) != RecordRestrictions.None)
                marks.Add(mark);
        }
        return marks;
    }

    /// <summary>
    /// The records among <paramref name="recordIds"/> that carry a mark which closes everybody on them: any but Juvenile, which
    /// closes only its juvenile subjects (D15). As stored, with what this save has changed and not written yet.
    /// </summary>
    private static async Task<HashSet<Guid>> MarkedAsync(AppDbContext db, List<Guid> recordIds, CancellationToken cancellationToken)
    {
        const int others = ~(int)RecordRestrictions.Juvenile;
        var marked = await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => recordIds.Contains(r.RecordId) && (r.Restrictions & others) != 0)
            .Select(r => r.RecordId).ToHashSetAsync(cancellationToken);
        foreach (var entry in db.ChangeTracker.Entries<RestrictedRecord>().Where(e => recordIds.Contains(e.Entity.RecordId)))
            if (entry.State is not (EntityState.Deleted or EntityState.Detached) && (entry.Entity.Restrictions & others) != 0)
                marked.Add(entry.Entity.RecordId);
            else
                marked.Remove(entry.Entity.RecordId);
        return marked;
    }

    /// <summary>
    /// The names on <paramref name="recordIds"/> (incidents, arrests, citations, field contacts), deleted links included, and every name
    /// with a row for one of them, read past every filter.
    /// </summary>
    private static async Task<HashSet<Guid>> NamesOnAsync(DbContext db, List<Guid> recordIds, CancellationToken cancellationToken)
    {
        var names = new HashSet<Guid>();
        names.UnionWith(await db.Set<NameInvolvement>().IgnoreQueryFilters().AsNoTracking()
            .Where(i => recordIds.Contains(i.OwnerId)).Select(i => i.NameId).Distinct().ToListAsync(cancellationToken));
        names.UnionWith((await db.Set<Arrest>().IgnoreQueryFilters().AsNoTracking()
            .Where(a => recordIds.Contains(a.Id) && a.NameId != null).Select(a => a.NameId).ToListAsync(cancellationToken)).OfType<Guid>());
        names.UnionWith((await db.Set<Citation>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => recordIds.Contains(c.Id) && c.DefendantNameId != null).Select(c => c.DefendantNameId).ToListAsync(cancellationToken)).OfType<Guid>());
        names.UnionWith((await db.Set<Incident>().IgnoreQueryFilters().AsNoTracking()
            .Where(i => recordIds.Contains(i.Id)).SelectMany(i => i.Offenders)
            .Where(o => o.NameId != null).Select(o => o.NameId).ToListAsync(cancellationToken)).OfType<Guid>());
        names.UnionWith((await db.Set<Incident>().IgnoreQueryFilters().AsNoTracking()
            .Where(i => recordIds.Contains(i.Id)).SelectMany(i => i.Victims)
            .Where(v => v.NameId != null).Select(v => v.NameId).ToListAsync(cancellationToken)).OfType<Guid>());
        names.UnionWith((await db.Set<FieldContact>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => recordIds.Contains(c.Id)).SelectMany(c => c.Persons)
            .Where(p => p.NameId != null).Select(p => p.NameId).ToListAsync(cancellationToken)).OfType<Guid>());
        names.UnionWith((await db.Set<PropertyInvolvement>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => recordIds.Contains(p.OwnerId) && p.OwnerNameId != null).Select(p => p.OwnerNameId).ToListAsync(cancellationToken)).OfType<Guid>());
        foreach (var v in await db.Set<VehicleInvolvement>().IgnoreQueryFilters().AsNoTracking()
                     .Where(v => recordIds.Contains(v.OwnerId) && (v.DriverNameId != null || v.OwnerNameId != null))
                     .Select(v => new { v.DriverNameId, v.OwnerNameId }).ToListAsync(cancellationToken))
            names.UnionWith(new[] { v.DriverNameId, v.OwnerNameId }.OfType<Guid>());
        names.UnionWith(await db.Set<CaseFiling>().IgnoreQueryFilters().AsNoTracking()
            .Where(f => recordIds.Contains(f.IncidentId)).Select(f => f.DefendantNameId).Distinct().ToListAsync(cancellationToken));
        names.UnionWith(await db.Set<JuvenileOnlyNameRecord>().AsNoTracking()
            .Where(j => recordIds.Contains(j.RecordId)).Select(j => j.NameId).Distinct().ToListAsync(cancellationToken));
        return names;
    }

    /// <summary>
    /// Each name's family: the name at the end of its merge chain (itself when not retired), with every name retired into
    /// it, directly or through another. Keyed by that name; a name that does not exist is a family of one.
    /// </summary>
    private static async Task<Dictionary<Guid, List<Guid>>> FamiliesAsync(DbContext db, IEnumerable<Guid> nameIds, CancellationToken cancellationToken)
    {
        var names = db.Set<Name>().IgnoreQueryFilters().AsNoTracking();

        // Up each chain to its end.
        var endOf = nameIds.Distinct().ToDictionary(id => id, id => id);
        var frontier = endOf.Keys.ToList();
        for (var depth = 0; depth < MaxChain && frontier.Count > 0; depth++)
        {
            var into = await names.Where(n => frontier.Contains(n.Id) && n.MergedIntoNameId != null)
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value })
                .ToDictionaryAsync(n => n.Id, n => n.Into, cancellationToken);
            if (into.Count == 0)
                break;
            foreach (var id in endOf.Keys.ToList())
                if (into.TryGetValue(endOf[id], out var next))
                    endOf[id] = next;
            frontier = into.Values.Distinct().ToList();
        }

        // Down from each end to every name retired into it.
        var families = endOf.Values.Distinct().ToDictionary(end => end, end => new List<Guid> { end });
        var familyOf = families.Keys.ToDictionary(end => end, end => end);
        frontier = families.Keys.ToList();
        for (var depth = 0; depth < MaxChain && frontier.Count > 0; depth++)
        {
            var retired = await names.Where(n => n.MergedIntoNameId != null && frontier.Contains(n.MergedIntoNameId.Value))
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value })
                .ToListAsync(cancellationToken);
            frontier = [];
            foreach (var r in retired.Where(r => !familyOf.ContainsKey(r.Id)))
            {
                var end = familyOf[r.Into];
                familyOf[r.Id] = end;
                families[end].Add(r.Id);
                frontier.Add(r.Id);
            }
        }
        return families;
    }

    /// <summary>Every place <paramref name="nameIds"/> are on an incident, arrest, citation or field contact, deleted records included, read past every filter.</summary>
    private static async Task<List<Appearance>> AppearancesAsync(DbContext db, List<Guid> nameIds, CancellationToken cancellationToken)
    {
        var restrictable = RestrictableRecordTypes.All.ToList();
        var found = new List<Appearance>();
        found.AddRange((await db.Set<NameInvolvement>().IgnoreQueryFilters().AsNoTracking()
                .Where(i => nameIds.Contains(i.NameId) && !i.IsDeleted && restrictable.Contains(i.OwnerType))
                .Select(i => new { i.NameId, i.OwnerType, i.OwnerId })
                .ToListAsync(cancellationToken))
            .Select(i => new Appearance(i.NameId, i.OwnerType, i.OwnerId)));
        found.AddRange((await db.Set<Arrest>().IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.NameId != null && nameIds.Contains(a.NameId.Value))
                .Select(a => new { NameId = a.NameId!.Value, a.Id })
                .ToListAsync(cancellationToken))
            .Select(a => new Appearance(a.NameId, RestrictableRecordTypes.Arrest, a.Id)));
        found.AddRange((await db.Set<Citation>().IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.DefendantNameId != null && nameIds.Contains(c.DefendantNameId.Value))
                .Select(c => new { NameId = c.DefendantNameId!.Value, c.Id })
                .ToListAsync(cancellationToken))
            .Select(c => new Appearance(c.NameId, RestrictableRecordTypes.Citation, c.Id)));
        found.AddRange((await db.Set<Incident>().IgnoreQueryFilters().AsNoTracking()
                .SelectMany(i => i.Offenders)
                .Where(o => o.NameId != null && nameIds.Contains(o.NameId.Value))
                .Select(o => new { NameId = o.NameId!.Value, o.IncidentId })
                .ToListAsync(cancellationToken))
            .Select(o => new Appearance(o.NameId, RestrictableRecordTypes.Incident, o.IncidentId)));
        found.AddRange((await db.Set<Incident>().IgnoreQueryFilters().AsNoTracking()
                .SelectMany(i => i.Victims)
                .Where(v => v.NameId != null && nameIds.Contains(v.NameId.Value))
                .Select(v => new { NameId = v.NameId!.Value, v.IncidentId })
                .ToListAsync(cancellationToken))
            .Select(v => new Appearance(v.NameId, RestrictableRecordTypes.Incident, v.IncidentId)));
        found.AddRange((await db.Set<FieldContact>().IgnoreQueryFilters().AsNoTracking()
                .SelectMany(c => c.Persons)
                .Where(p => p.NameId != null && nameIds.Contains(p.NameId.Value))
                .Select(p => new { NameId = p.NameId!.Value, p.FieldContactId })
                .ToListAsync(cancellationToken))
            .Select(p => new Appearance(p.NameId, RestrictableRecordTypes.FieldContact, p.FieldContactId)));
        // A property item's owner, a vehicle's driver or owner on a report, and a filing's defendant (the case's incident):
        // a record its reader sees shows them, so they count as a place on it.
        found.AddRange((await db.Set<PropertyInvolvement>().IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.OwnerNameId != null && nameIds.Contains(p.OwnerNameId.Value) && !p.IsDeleted && restrictable.Contains(p.OwnerType))
                .Select(p => new { NameId = p.OwnerNameId!.Value, p.OwnerType, p.OwnerId })
                .ToListAsync(cancellationToken))
            .Select(p => new Appearance(p.NameId, p.OwnerType, p.OwnerId)));
        foreach (var v in await db.Set<VehicleInvolvement>().IgnoreQueryFilters().AsNoTracking()
                     .Where(v => ((v.DriverNameId != null && nameIds.Contains(v.DriverNameId.Value))
                                  || (v.OwnerNameId != null && nameIds.Contains(v.OwnerNameId.Value)))
                                 && !v.IsDeleted && restrictable.Contains(v.OwnerType))
                     .Select(v => new { v.DriverNameId, v.OwnerNameId, v.OwnerType, v.OwnerId })
                     .ToListAsync(cancellationToken))
        {
            if (v.DriverNameId is { } driver && nameIds.Contains(driver))
                found.Add(new Appearance(driver, v.OwnerType, v.OwnerId));
            if (v.OwnerNameId is { } owner && nameIds.Contains(owner))
                found.Add(new Appearance(owner, v.OwnerType, v.OwnerId));
        }
        found.AddRange((await db.Set<CaseFiling>().IgnoreQueryFilters().AsNoTracking()
                .Where(f => nameIds.Contains(f.DefendantNameId) && !f.IsDeleted)
                .Select(f => new { f.DefendantNameId, f.IncidentId })
                .ToListAsync(cancellationToken))
            .Select(f => new Appearance(f.DefendantNameId, RestrictableRecordTypes.Incident, f.IncidentId)));
        return found;
    }

    /// <summary>
    /// Serialises the work on these names for the rest of the save's transaction (PostgreSQL only), as the records are:
    /// the table in ROW EXCLUSIVE mode and an advisory lock per name, in key order, or the table in EXCLUSIVE mode for a
    /// save over more names than <see cref="RecordRestrictionStamper.MostRecordLocks"/>. Names in <paramref name="locked"/>
    /// are held already.
    /// </summary>
    private static async Task LockAsync(AppDbContext db, IEnumerable<Guid> nameIds, HashSet<Guid> locked, CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql())
            return;
        var wanted = nameIds.Where(id => !locked.Contains(id)).Distinct().ToList();
        if (wanted.Count == 0)
            return;
        if (locked.Contains(Guid.Empty))
            return; // the whole table is held
        if (locked.Count + wanted.Count > RecordRestrictionStamper.MostRecordLocks)
        {
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"JuvenileOnlyNameRecords\" IN EXCLUSIVE MODE", cancellationToken);
            locked.Add(Guid.Empty);
            locked.UnionWith(wanted);
            return;
        }
        if (locked.Count == 0)
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"JuvenileOnlyNameRecords\" IN ROW EXCLUSIVE MODE", cancellationToken);
        var keys = wanted.Select(id => id.GetHashCode()).Distinct().Order().ToArray();
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, k) FROM (SELECT k FROM unnest({1}) AS k ORDER BY k) AS ordered",
            [NameLockSpace, keys], cancellationToken);
        locked.UnionWith(wanted);
    }
}
