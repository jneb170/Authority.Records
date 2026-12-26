using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Names.Queries.GetNameLastReport;

/// <summary>
/// The newest report of the caller's agency that names the person or organization, among those the caller may open, for the header of
/// its page (roadmap 4.13; the owner's ruling of 25 December 2026). Null when the name is not visible to the caller. Needs
/// <see cref="Permissions.RecordsRead"/> as well, as a report's people do: without it the request is refused before the name is looked up.
/// Each report type the caller cannot read is named in <see cref="NameLastReportDto.WithheldReportTypes"/>. Any other report left out
/// (sealed, restricted, outside the caller's read scope, another agency's, or one that shows the person by a pseudonym) is not told of.
/// </summary>
[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record GetNameLastReportQuery(Guid NameId) : IRequest<NameLastReportDto?>;
