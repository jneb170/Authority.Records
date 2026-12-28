using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationById;

[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId), OpensRecord = true)]
public sealed record GetCitationByIdQuery(Guid CitationId) : IRequest<CitationDto?>
{
    /// <summary>
    /// The addresses copied with the defendant as recorded, with no protected person's name left out (<c>CopiedAddressWords</c>; roadmap 1.12, 1.27): for a
    /// court order's return package, which gives the court the whole record. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}
