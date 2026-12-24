using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.CreateLocation;

/// <summary>
/// Adds a location to the master index. <see cref="Kind"/> and what follows it are roadmap 1.12's: a caller that sends no kind
/// makes a street address, and is never asked for what the agency requires of a location (<c>LocationRequiredFields</c>), which
/// its form may not show.
/// </summary>
/// <param name="CheckMatches">The caller can ask its user about a strong match in the index (D12); left out, it is refused for none.</param>
[RequiresPermission(Permissions.LocationWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateLocationCommand(
    [property: AuditRedact(AuditMask.Omit)] string StreetAddress,
    string City,
    [property: AuditRedact(AuditMask.Omit)] string? StreetNumber = null,
    Guid? PreDirectionId = null,
    Guid? StreetTypeId = null,
    Guid? PostDirectionId = null,
    Guid? StateId = null,
    Guid? CountryId = null,
    string? Zip = null,
    string? AptSuite = null,
    string? Coordinates = null,
    string? CommonPlaceName = null,
    string? Comments = null,
    [property: AuditRedact(AuditMask.Omit)] string? Address = null,
    string? Kind = null,
    Guid? CrossPreDirectionId = null,
    [property: AuditRedact(AuditMask.Omit)] string? CrossStreetName = null,
    Guid? CrossStreetTypeId = null,
    Guid? CrossPostDirectionId = null,
    string? UnitType = null,
    string? County = null,
    string? PlaceDescription = null,
    IReadOnlyList<string>? PlaceNames = null,
    string? PremiseTypeCode = null,
    int? Floors = null,
    double? Latitude = null,
    double? Longitude = null,
    string? CoordinateSource = null,
    int? CoordinateAccuracyMeters = null,
    string? GeocodeQuality = null,
    bool CheckMatches = false,
    IReadOnlyList<Guid>? ConfirmedDifferentFrom = null)
    : IRequest<long>, IRateLimitedCommand, ILocationContentFields, ICreatesLocationFromText, IChecksForDuplicateLocations;
