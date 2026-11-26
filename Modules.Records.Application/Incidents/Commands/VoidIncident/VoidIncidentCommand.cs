using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.VoidIncident;

/// <summary>
/// Voids an Open, Closed or Archived incident with a reason (issue #122). Drafts are deleted
/// instead. Voiding is a supervisory act, like delete and restore.
/// </summary>
[RequiresPermission(Permissions.IncidentVoid)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record VoidIncidentCommand(Guid IncidentId, string Reason) : IRequest;
