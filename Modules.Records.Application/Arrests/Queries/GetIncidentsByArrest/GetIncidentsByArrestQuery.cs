using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetIncidentsByArrest;

/// <summary>
/// The incidents the arrest is linked to. Refused to a reader who cannot read incidents, whose list would otherwise
/// read as none (roadmap 1.3).
/// </summary>
[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetIncidentsByArrestQuery(Guid ArrestId) : IRequest<IReadOnlyList<IncidentArrestLinkDto>>;
