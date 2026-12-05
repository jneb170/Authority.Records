using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentById;

[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId), OpensRecord = true)]
public sealed record GetIncidentByIdQuery(Guid IncidentId) : IRequest<IncidentDto?>;
