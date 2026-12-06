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
public sealed record VoidIncidentCommand(Guid IncidentId, string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}
