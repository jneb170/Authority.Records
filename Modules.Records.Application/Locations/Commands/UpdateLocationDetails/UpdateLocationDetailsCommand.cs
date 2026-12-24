using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.UpdateLocationDetails;

/// <summary>
/// The save of a form that knows only a street address's first fields (the React screen before 1.12 PR 8, the demo): it changes
/// those and leaves the location's other fields as they are, and is refused for a location of another kind (D9). It gives the point
/// as text, which is read when it was changed (<c>Location.UpdateDetails</c>).
/// <c>SaveLocationCommand</c> saves a location whole.
/// </summary>
[RequiresPermission(Permissions.LocationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Location, SubjectKey = nameof(LocationId))]
public sealed record UpdateLocationDetailsCommand(
    Guid LocationId,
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
    // 1.25 PR 5: the version of the location the screen read; a save over a newer one is refused. Required by the validator
    // (RecordVersionRules, 1.25 cleanup B).
    Guid? ExpectedVersion = null) : IRequest, ILocationFields;
