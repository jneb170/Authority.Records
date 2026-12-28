using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Locations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.DTOs;

/// <summary>
/// A location of the index that may be the one being entered (roadmap 1.12, D12), as the caller's screens show it, with what matched.
/// </summary>
/// <param name="Kind">What the location is: Address, Intersection, NamedPlace, DescribedPlace or CoordinatesOnly.</param>
/// <param name="StreetLine">The street, the two streets of an intersection, or what says where another kind is.</param>
/// <param name="Unit">The unit with its type, "STE 400"; null when there is none.</param>
/// <param name="IsDeleted">The location was deleted, and can be restored. Shown only to a caller who may see deleted locations.</param>
/// <param name="Strength">Strong is the same place by what both say. Everything below it only supports.</param>
/// <param name="HasConflicts">Something both locations say differs, such as the ZIP code.</param>
public sealed record LocationMatchDto(
    Guid LocationId,
    long RecordNumber,
    string Kind,
    string StreetLine,
    string? Unit,
    string City,
    string? Zip,
    IReadOnlyList<string> PlaceNames,
    bool IsDeleted,
    int Score,
    MatchStrength Strength,
    bool HasConflicts,
    IReadOnlyList<MatchEvidenceDto> Evidence) : IAuditSubject
{
    /// <summary>The location, for the audit row of the search or the refused save that returned it.</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Location, LocationId, RecordNumber);

    internal static LocationMatchDto From(LocationDto location, bool isDeleted, LocationMatchResult result) => new(
        location.Id,
        location.RecordNumber,
        location.Kind,
        LocationAddressFormatter.StreetLine(location),
        LocationAddressFormatter.Unit(location.UnitType, location.AptSuite),
        location.City,
        location.Zip,
        location.PlaceNames,
        isDeleted,
        result.Score,
        result.Strength,
        result.HasConflicts,
        [.. result.Evidence.Select(MatchEvidenceDto.From)]);
}
