using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;

[RequiresPermission(Permissions.IncidentDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SoftDeleteIncidentCommand(Guid IncidentId) : IRequest;
