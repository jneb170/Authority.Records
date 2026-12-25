using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>The area of one of the agency's layers that a report is in (roadmap 1.12, D19), by the boundaries of the day it happened.</summary>
/// <param name="LayerKind">One of <c>AreaLayerKinds</c>.</param>
/// <param name="VersionId">The boundary version it was placed by.</param>
/// <param name="EffectiveOn">The first day of that version.</param>
/// <param name="Method">
/// AddressRange, Polygon, NoCoordinates (it is in none that is known, for want of a location or of a point) or OutsideAreas.
/// </param>
/// <param name="Retro">The report happened before the layer's first boundaries and was placed by those: they are later than it is.</param>
/// <param name="AreaCode">Null, as <paramref name="AreaName"/>, when the report is in none of the layer's areas.</param>
/// <param name="AreaName">The area's name in that version.</param>
public sealed record ReportAreaDto(
    Guid LayerId, string LayerKind, string LayerName, Guid VersionId, DateOnly EffectiveOn, string Method, bool Retro, string? AreaCode, string? AreaName);

/// <summary>
/// Reads the areas reports are stamped with. An area says where a report happened, as its location does, so it is read only through the report
/// (roadmap 1.12, D20): of one by the id its own reader found, and counted only among those the caller may see.
/// </summary>
internal static class ReportAreaReader
{
    /// <summary>The areas of one report, by the name of the layer; none for a caller who may not read locations, who is not shown the report's either.</summary>
    /// <param name="ownerId">A report that the caller read through its visibility filter: this asks nothing about it.</param>
    public static async Task<IReadOnlyList<ReportAreaDto>> OfReportAsync(
        IApplicationDbContext db, string ownerType, Guid ownerId, CancellationToken cancellationToken) =>
        !db.Access.CanReadLocations
            ? []
            : await (from stamp in db.ReportAreaStamps
                     join layer in db.AreaLayers on stamp.LayerId equals layer.Id
                     join version in db.AreaLayerVersions on stamp.VersionId equals version.Id
                     where stamp.OwnerId == ownerId && stamp.OwnerType == ownerType
                     orderby layer.FoldedName
                     select new ReportAreaDto(
                         layer.Id, layer.Kind, layer.Name, version.Id, version.EffectiveOn, stamp.Method, stamp.Retro, stamp.AreaCode, stamp.AreaName))
                .AsNoTracking()
                .ToListAsync(cancellationToken);

    /// <summary>
    /// How many of the stamps are of reports the caller may see. A day's reports counted whole would say that one of them is kept from the caller.
    /// </summary>
    public static Task<int> CountVisibleAsync(IApplicationDbContext db, IQueryable<ReportAreaStamp> stamps, CancellationToken cancellationToken)
    {
        var incidents = db.Incidents.WhereVisibleTo(db.Access).Select(i => i.Id);
        var arrests = db.Arrests.WhereVisibleTo(db.Access).Select(a => a.Id);
        var citations = db.Citations.WhereVisibleTo(db.Access).Select(c => c.Id);
        var contacts = db.FieldContacts.WhereVisibleTo(db.Access).Select(c => c.Id);
        return stamps.CountAsync(
            s => incidents.Any(id => id == s.OwnerId) || arrests.Any(id => id == s.OwnerId)
                 || citations.Any(id => id == s.OwnerId) || contacts.Any(id => id == s.OwnerId),
            cancellationToken);
    }
}
