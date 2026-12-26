using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Locations.Commands.SaveLocation;

/// <summary>
/// Saves a location of any kind whole (roadmap 1.12, D9): every field is replaced, so one left out is cleared. A caller that
/// knows only a street address's first fields sends <c>UpdateLocationDetailsCommand</c>, which leaves the rest as they are.
/// The point is <see cref="Latitude"/> and <see cref="Longitude"/>. <see cref="Coordinates"/> is not read: it may be left out, or sent
/// back as it was read, and a point given in it alone is refused rather than lost.
/// </summary>
/// <param name="CheckMatches">The caller can ask its user about a strong match in the index (D12). Asked only of a save that changes what the
/// match is made of; left out, the save is refused for none.</param>
[RequiresPermission(Permissions.LocationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Location, SubjectKey = nameof(LocationId))]
public sealed record SaveLocationCommand(
    Guid LocationId,
    string? Kind,
    [property: AuditRedact(AuditMask.Omit)] string StreetAddress = "",
    string City = "",
    [property: AuditRedact(AuditMask.Omit)] string? StreetNumber = null,
    Guid? PreDirectionId = null,
    Guid? StreetTypeId = null,
    Guid? PostDirectionId = null,
    Guid? CrossPreDirectionId = null,
    [property: AuditRedact(AuditMask.Omit)] string? CrossStreetName = null,
    Guid? CrossStreetTypeId = null,
    Guid? CrossPostDirectionId = null,
    string? UnitType = null,
    string? AptSuite = null,
    string? County = null,
    Guid? StateId = null,
    Guid? CountryId = null,
    string? Zip = null,
    string? Coordinates = null,
    string? PlaceDescription = null,
    string? CommonPlaceName = null,
    IReadOnlyList<string>? PlaceNames = null,
    string? PremiseTypeCode = null,
    int? Floors = null,
    string? Comments = null,
    [property: AuditRedact(AuditMask.Omit)] string? Address = null,
    // The version of the location the screen read; a save over a newer one is refused. Required by the validator.
    Guid? ExpectedVersion = null,
    double? Latitude = null,
    double? Longitude = null,
    string? CoordinateSource = null,
    int? CoordinateAccuracyMeters = null,
    string? GeocodeQuality = null,
    bool CheckMatches = false,
    IReadOnlyList<Guid>? ConfirmedDifferentFrom = null,
    // Takes away the recorded coordinate text that nobody could read as a point (D11). Nothing where the save gives a point, which replaces it.
    bool DismissUnreadCoordinates = false) : IRequest, ILocationContentFields, IChecksForDuplicateLocations;
