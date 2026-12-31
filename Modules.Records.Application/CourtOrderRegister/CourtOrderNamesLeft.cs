using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>A name record that an order leaves on no other record that the reader may open.</summary>
public sealed record CourtOrderNameLeftDto(Guid NameId, long RecordNumber);

/// <summary>
/// The name records that stay behind when an order to destroy is carried out (roadmap 1.20 PR 7b-4, item 7): somebody on a record it takes away, or taken out of
/// one, whose name record is not on the order itself. The page says so beforehand, while the name record can still be put on the order (D16).
/// </summary>
internal static class CourtOrderNamesLeft
{
    /// <summary>
    /// Of the people on the lines <paramref name="readable"/> lets the reader see, those whose name record is then on no other record that the reader may open.
    /// Worked out from those records alone, so that the answer is the same whether or not a record closed to the reader has the person: that one is told of
    /// nowhere. A record that says nothing of its people to the reader (<see cref="CourtOrderInvolvements.WithheldAsync"/>), a deleted one, and a line the reader
    /// cannot see count as one they may not open, and what a module the reader has no read of says of the person does not count either.
    /// </summary>
    /// <returns>Null for an order that destroys nothing, or did already, and for a reader who does not read name records.</returns>
    public static async Task<IReadOnlyList<CourtOrderNameLeftDto>?> ReadAsync(
        IApplicationDbContext db, ICurrentUserContext user, RecordAccess access, CourtOrder order, IReadOnlySet<Guid> readable, CancellationToken cancellationToken)
    {
        if (order.Effect != CourtOrders.Remove || !order.IsBeforeCarryOut || !access.CanReadNames)
            return null;
        var lines = order.ScopeLines.Where(l => readable.Contains(l.Id)).ToList();
        var gone = lines.Where(l => l.Disposition == CourtOrders.Remove && l.RecordType != CourtOrders.NameRecord).Select(l => l.RecordId).ToHashSet();
        var takenOut = lines.Where(l => CourtOrders.TakesPersonOut(l.Disposition) && l.PersonNameId is not null).ToList();
        if (gone.Count == 0 && takenOut.Count == 0)
            return [];

        // Everybody on what goes, and whoever is taken out of what stays, each by every name record merged with theirs.
        var on = await CourtOrderNameFieldReading.NamesOnAsync(db, [.. gone], cancellationToken);
        var people = await CourtOrderNameFieldReading.PeopleAsync(
            db, on.Values.SelectMany(n => n).Concat(takenOut.Select(l => l.PersonNameId!.Value)).ToHashSet(), cancellationToken);
        var ids = people.Keys.ToList();
        var names = await db.NameReadModels.AsNoTracking().WhereVisibleTo(access)
            .Where(n => ids.Contains(n.Id) && !db.Names.Any(x => x.Id == n.Id && x.MergedIntoNameId != null))
            .Select(n => new { n.Id, n.RecordNumber }).ToListAsync(cancellationToken);
        var onOrder = lines.Where(l => l.RecordType == CourtOrders.NameRecord && l.Disposition == CourtOrders.Remove).Select(l => l.RecordId).ToHashSet();
        names.RemoveAll(n => people[n.Id].Overlaps(onOrder));
        if (names.Count == 0)
            return [];

        var seen = await SeenOnAsync(db, access, names.SelectMany(n => people[n.Id]).Distinct().ToList(), cancellationToken);
        // Only somebody the reader finds on a record that goes, by what they may read of it: nobody whom the record names as the driver of a vehicle, for one, to
        // a reader who has no read of vehicles.
        var leaves = seen.Where(r => gone.Contains(r.RecordId)).Select(r => r.NameId)
            .Concat(takenOut.SelectMany(l => people[l.PersonNameId!.Value])).ToHashSet();
        bool GoesFrom((string RecordType, Guid RecordId, Guid NameId) r) =>
            gone.Contains(r.RecordId) || takenOut.Exists(l => l.RecordId == r.RecordId && people[l.PersonNameId!.Value].Contains(r.NameId));
        var elsewhere = seen.Where(r => !GoesFrom(r)).ToList();
        var records = elsewhere.Select(r => (r.RecordType, r.RecordId)).Distinct().ToList();
        var open = await LiveAsync(db, await CourtOrderRules.ReadableAmongAsync(db, access, records, cancellationToken), cancellationToken);
        var withheld = await CourtOrderInvolvements.WithheldAsync(db, user, access, open, withArrests: true, cancellationToken);
        var stays = elsewhere.Where(r => open.Contains((r.RecordType, r.RecordId)) && !withheld.Contains(r.RecordId)).Select(r => r.NameId).ToHashSet();
        return names.Where(n => people[n.Id].Overlaps(leaves) && !people[n.Id].Overlaps(stays))
            .OrderBy(n => n.RecordNumber).Select(n => new CourtOrderNameLeftDto(n.Id, n.RecordNumber)).ToList();
    }

    /// <summary>
    /// The records that have one of <paramref name="names"/> on them, as far as the reader's permissions and what is closed to them let them see it, deleted ones among
    /// them: an order reaches those too (D8). Whether the reader may open the record that somebody is linked to is asked after.
    /// </summary>
    private static async Task<HashSet<(string RecordType, Guid RecordId, Guid NameId)>> SeenOnAsync(
        IApplicationDbContext db, RecordAccess access, List<Guid> names, CancellationToken cancellationToken)
    {
        var found = new HashSet<(string RecordType, Guid RecordId, Guid NameId)>();
        void Add(string type, Guid record, Guid? name)
        {
            if (name is { } id && names.Contains(id))
                found.Add((type, record, id));
        }

        foreach (var a in await db.Arrests.AsNoTracking().WhereReadableDeletedOrNot(access).Where(a => a.NameId != null && names.Contains(a.NameId.Value))
                     .Select(a => new { a.Id, a.NameId }).ToListAsync(cancellationToken))
            Add(CourtOrders.ArrestRecord, a.Id, a.NameId);
        foreach (var c in await db.Citations.AsNoTracking().WhereReadableDeletedOrNot(access)
                     .Where(c => c.DefendantNameId != null && names.Contains(c.DefendantNameId.Value))
                     .Select(c => new { c.Id, c.DefendantNameId }).ToListAsync(cancellationToken))
            Add(CourtOrders.CitationRecord, c.Id, c.DefendantNameId);
        foreach (var o in await db.Incidents.AsNoTracking().WhereReadableDeletedOrNot(access).SelectMany(i => i.Offenders, (i, o) => new { i.Id, o.NameId })
                     .Where(o => o.NameId != null && names.Contains(o.NameId.Value)).ToListAsync(cancellationToken))
            Add(CourtOrders.IncidentRecord, o.Id, o.NameId);
        foreach (var v in await db.Incidents.AsNoTracking().WhereReadableDeletedOrNot(access).SelectMany(i => i.Victims, (i, v) => new { i.Id, v.NameId })
                     .Where(v => v.NameId != null && names.Contains(v.NameId.Value)).ToListAsync(cancellationToken))
            Add(CourtOrders.IncidentRecord, v.Id, v.NameId);
        foreach (var p in await db.FieldContacts.AsNoTracking().WhereReadableDeletedOrNot(access).SelectMany(c => c.Persons, (c, p) => new { c.Id, p.NameId })
                     .Where(p => p.NameId != null && names.Contains(p.NameId.Value)).ToListAsync(cancellationToken))
            Add(CourtOrders.FieldContactRecord, p.Id, p.NameId);
        foreach (var w in await db.Warrants.AsNoTracking().WhereVisibleTo(access).Where(w => names.Contains(w.SubjectNameId))
                     .Select(w => new { w.Id, w.SubjectNameId }).ToListAsync(cancellationToken))
            Add(CourtOrders.WarrantRecord, w.Id, w.SubjectNameId);
        foreach (var p in await db.ProtectionOrders.AsNoTracking().WhereVisibleTo(access).SelectMany(o => o.Parties, (o, p) => new { o.Id, p.NameId })
                     .Where(p => names.Contains(p.NameId)).ToListAsync(cancellationToken))
            Add(CourtOrders.ProtectionOrderRecord, p.Id, p.NameId);

        // The people linked to a record, and for whoever reads that index the owner of an item on it and the driver and owner of a vehicle.
        foreach (var i in await db.NameInvolvements.AsNoTracking().Where(i => names.Contains(i.NameId))
                     .Select(i => new { i.OwnerType, i.OwnerId, i.NameId }).Distinct().ToListAsync(cancellationToken))
            Add(i.OwnerType, i.OwnerId, i.NameId);
        if (access.CanReadProperty)
            foreach (var p in await db.PropertyInvolvements.AsNoTracking().Where(p => p.OwnerNameId != null && names.Contains(p.OwnerNameId.Value))
                         .Select(p => new { p.OwnerType, p.OwnerId, p.OwnerNameId }).Distinct().ToListAsync(cancellationToken))
                Add(p.OwnerType, p.OwnerId, p.OwnerNameId);
        if (access.CanReadVehicles)
            foreach (var v in await db.VehicleInvolvements.AsNoTracking()
                         .Where(v => (v.DriverNameId != null && names.Contains(v.DriverNameId.Value)) || (v.OwnerNameId != null && names.Contains(v.OwnerNameId.Value)))
                         .Select(v => new { v.OwnerType, v.OwnerId, v.DriverNameId, v.OwnerNameId }).ToListAsync(cancellationToken))
            {
                Add(v.OwnerType, v.OwnerId, v.DriverNameId);
                Add(v.OwnerType, v.OwnerId, v.OwnerNameId);
            }
        foreach (var f in await NameMergeLinkView.FilingsOnVisibleCases(db, access).Where(f => names.Contains(f.DefendantNameId))
                     .Select(f => new { f.IncidentId, f.DefendantNameId }).ToListAsync(cancellationToken))
            Add(CourtOrders.IncidentRecord, f.IncidentId, f.DefendantNameId);
        return found;
    }

    /// <summary>Those of <paramref name="records"/> that are not deleted.</summary>
    private static async Task<HashSet<(string RecordType, Guid RecordId)>> LiveAsync(
        IApplicationDbContext db, IReadOnlySet<(string RecordType, Guid RecordId)> records, CancellationToken cancellationToken)
    {
        var ids = records.Select(r => r.RecordId).ToList();
        var deleted = (await db.Incidents.IgnoreQueryFilters(SoftDelete).AsNoTracking().Where(i => ids.Contains(i.Id) && i.IsDeleted).Select(i => i.Id).ToListAsync(cancellationToken))
            .Concat(await db.Arrests.IgnoreQueryFilters(SoftDelete).AsNoTracking().Where(a => ids.Contains(a.Id) && a.IsDeleted).Select(a => a.Id).ToListAsync(cancellationToken))
            .Concat(await db.Citations.IgnoreQueryFilters(SoftDelete).AsNoTracking().Where(c => ids.Contains(c.Id) && c.IsDeleted).Select(c => c.Id).ToListAsync(cancellationToken))
            .Concat(await db.FieldContacts.IgnoreQueryFilters(SoftDelete).AsNoTracking().Where(c => ids.Contains(c.Id) && c.IsDeleted).Select(c => c.Id).ToListAsync(cancellationToken))
            .ToHashSet();
        return records.Where(r => !deleted.Contains(r.RecordId)).ToHashSet();
    }

    private static readonly string[] SoftDelete = [QueryFilterNames.SoftDelete];
}
