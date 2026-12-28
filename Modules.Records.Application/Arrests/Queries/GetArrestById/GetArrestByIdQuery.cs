using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestById;

[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId), OpensRecord = true)]
public sealed record GetArrestByIdQuery(Guid ArrestId) : IRequest<ArrestDto?>
{
    /// <summary>
    /// The addresses copied with the person as recorded, with no protected person's name left out (<c>CopiedAddressWords</c>; roadmap 1.12, 1.27): for a court
    /// order's return package, which gives the court the whole record. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}
