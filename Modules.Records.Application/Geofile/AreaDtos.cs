using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>One of the agency's area layers (roadmap 1.12, D14).</summary>
/// <param name="Kind">One of <c>AreaLayerKinds</c>.</param>
/// <param name="ParentLayerId">The layer whose areas hold this one's.</param>
/// <param name="InForceVersionId">The version in force on the agency's today; null before the first one's date, and with none activated.</param>
/// <param name="Versions">How many versions were activated.</param>
/// <param name="Drafts">How many were loaded and not activated.</param>
/// <param name="Version">Sent back by a change, so that one made from an older copy is refused.</param>
public sealed record AreaLayerDto(
    Guid Id, string Kind, string Name, Guid? ParentLayerId, bool UsableInPublicOutputs, Guid? InForceVersionId, int Versions, int Drafts,
    long Version);

/// <summary>A boundary version of a layer, without its areas.</summary>
/// <param name="Status">Draft, Active (the activated one with the latest date) or Superseded.</param>
/// <param name="RefusedCount">What of the file was refused and is not in the version.</param>
/// <param name="Box">The box around its shapes; null for a version loaded from address ranges.</param>
/// <param name="FarFromAgency">It lies more than 100 km from the map start the agency has set (never, when it has set none): it may be another place, or have its axes swapped.</param>
/// <param name="InForceToday">It is the one in force on the agency's today.</param>
/// <param name="InForceThrough">
/// The last day it is in force on, from <paramref name="EffectiveOn"/>; null when no later version ends it, and for a draft or a replaced
/// one, which are in force on no day.
/// </param>
/// <param name="ReplacedByVersionId">The version of the same date that took its place.</param>
/// <param name="ReportsToRederive">
/// Given where a version is put in force, else null: how many reports of the days it applies to have an area by other boundaries, among those
/// the caller may see. They keep it until a re-derive is asked for.
/// </param>
public sealed record AreaVersionDto(
    Guid Id, Guid LayerId, DateOnly EffectiveOn, string Status, string Format, string FileName, long FileBytes, string FileSha256,
    int AreaCount, int AddressRangeCount, int RefusedCount, AreaBox? Box, bool FarFromAgency, bool InForceToday, DateOnly? InForceThrough,
    Guid? ReplacedByVersionId, DateTime LoadedAtUtc, string? LoadedBy, DateTime? ActivatedAtUtc, string? ActivatedBy,
    int? ReportsToRederive = null);

/// <summary>An area of a version, by code.</summary>
/// <param name="AddressRanges">How many address ranges it has.</param>
/// <param name="Geometry">Its shape, only where it was asked for.</param>
public sealed record AreaDto(string Code, string Name, string? ParentCode, AreaBox? Box, int AddressRanges, AreaGeometryDto? Geometry);

/// <summary>A GeoJSON geometry: always a <c>MultiPolygon</c>, longitude first.</summary>
public sealed record AreaGeometryDto(string Type, double[][][][] Coordinates);

/// <summary>What an import made of a file.</summary>
/// <param name="Version">The draft.</param>
/// <param name="Refused">
/// The features or lines left out, in the file's order: the first 200 of them, <see cref="AreaVersionDto.RefusedCount"/> saying how many
/// there were.
/// </param>
public sealed record AreaImportDto(AreaVersionDto Version, IReadOnlyList<AreaFileProblem> Refused);

/// <summary>Which area of one of the agency's layers a location is in today (roadmap 1.12, D18).</summary>
/// <param name="LayerKind">One of <c>AreaLayerKinds</c>.</param>
/// <param name="VersionId">The layer's version in force today.</param>
/// <param name="Method">
/// AddressRange (the layer's table has the address), Polygon (its point is in the area's shape), NoCoordinates (it is in none that is known,
/// for want of a point) or OutsideAreas.
/// </param>
/// <param name="AddressMatched">The agency's own table of streets has the address, and in one area.</param>
/// <param name="AreaCode">Null, as the two after it, when the location is in none of the layer's areas.</param>
/// <param name="ParentCode">The code of the area above it, as a beat's district, where the file gave one.</param>
public sealed record LocationAreaDto(
    Guid LayerId, string LayerKind, string LayerName, Guid VersionId, DateOnly EffectiveOn, string Method, bool AddressMatched,
    string? AreaCode, string? AreaName, string? ParentCode);
