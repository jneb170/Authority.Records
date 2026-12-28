using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Queries.GetLocationById;

[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Location, SubjectKey = nameof(Id))]
public sealed record GetLocationByIdQuery(Guid Id) : IRequest<LocationDto?>
{
    /// <summary>
    /// The place's words as recorded, with no protected person's name left out (<c>PlaceWords</c>; roadmap 1.12, 1.27): for the prints and
    /// release copies, which have their own rule for it. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }

    /// <summary>For the Texas citation form, which keeps the true name (the owner's ruling of 6 December 2026). Never for a screen.</summary>
    public static GetLocationByIdQuery ForCitationForm(Guid id) => new(id) { AsRecorded = true };
}
