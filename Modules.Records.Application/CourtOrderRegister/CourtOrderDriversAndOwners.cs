using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Whom the vehicles and the items on a record name: who drove a vehicle, who owned it, and who owned an item (roadmap 1.20). Such a link points at a name
/// record of its own, which need be on the record in no other way: its list of people then does not show the person. A vehicle is on a report or an arrest,
/// an item on a citation too.
/// </summary>
internal static class CourtOrderDriversAndOwners
{
    /// <summary>The records whose vehicles or items name one of <paramref name="names"/>, with whom. As for the people on a record, only what is on it now.</summary>
    public static async Task<IReadOnlyList<(string RecordType, Guid RecordId, Guid NameId, bool ByVehicle)>> NamingAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> names, CancellationToken cancellationToken) =>
        names.Count == 0
            ? []
            : (await ReadAsync(db, access,
                v => (v.DriverNameId != null && names.Contains(v.DriverNameId.Value)) || (v.OwnerNameId != null && names.Contains(v.OwnerNameId.Value)),
                p => p.OwnerNameId != null && names.Contains(p.OwnerNameId.Value), withEnded: false, cancellationToken))
            .Where(x => names.Contains(x.NameId)).ToList();

    /// <summary>Everybody whom the vehicles and the items on the records <paramref name="recordIds"/> name.</summary>
    /// <param name="withEnded">Also those that were taken off the record since: it is still there that they were on it, and whose.</param>
    public static async Task<IReadOnlyList<(string RecordType, Guid RecordId, Guid NameId, bool ByVehicle)>> OnAsync(
        IApplicationDbContext db, RecordAccess access, string recordType, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken,
        bool withEnded = false) =>
        recordIds.Count == 0
            ? []
            : await ReadAsync(db, access,
                v => v.OwnerType == recordType && recordIds.Contains(v.OwnerId) && (v.DriverNameId != null || v.OwnerNameId != null),
                p => p.OwnerType == recordType && recordIds.Contains(p.OwnerId) && p.OwnerNameId != null, withEnded, cancellationToken);

    /// <summary>
    /// Whether <paramref name="access"/> may be told what names the person: vehicles and property have a read permission each, and without it nothing on the
    /// record shows the caller whom they name.
    /// </summary>
    public static bool MayBeTold(this RecordAccess access, bool byVehicle) => byVehicle ? access.CanReadVehicles : access.CanReadProperty;

    private static async Task<IReadOnlyList<(string RecordType, Guid RecordId, Guid NameId, bool ByVehicle)>> ReadAsync(
        IApplicationDbContext db, RecordAccess access, Expression<Func<VehicleInvolvement, bool>> vehicles, Expression<Func<PropertyInvolvement, bool>> items,
        bool withEnded, CancellationToken cancellationToken)
    {
        var ofVehicles = await db.VehicleInvolvements.AsNoTracking().ReadToDecide(access).Where(vehicles)
            .Where(v => withEnded || (v.UnlinkedAtUtc == null && !v.IsDeleted))
            .Select(v => new { v.OwnerType, v.OwnerId, v.DriverNameId, v.OwnerNameId }).ToListAsync(cancellationToken);
        var ofItems = await db.PropertyInvolvements.AsNoTracking().ReadToDecide(access).Where(items)
            .Where(p => withEnded || (p.UnlinkedAtUtc == null && !p.IsDeleted))
            .Select(p => new { p.OwnerType, p.OwnerId, p.OwnerNameId }).ToListAsync(cancellationToken);
        return ofVehicles.SelectMany(v => new[] { v.DriverNameId, v.OwnerNameId }.OfType<Guid>().Select(name => (v.OwnerType, v.OwnerId, name, true)))
            .Concat(ofItems.Select(p => (p.OwnerType, p.OwnerId, p.OwnerNameId!.Value, false))).Distinct().ToList();
    }
}
