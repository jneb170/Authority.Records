using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;

[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record ReleaseIncidentLockCommand(Guid IncidentId) : IRequest;
