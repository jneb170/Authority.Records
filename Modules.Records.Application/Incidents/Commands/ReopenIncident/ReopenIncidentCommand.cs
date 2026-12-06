using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ReopenIncident;

/// <summary>
/// Returns a closed incident to Open with a reason (issue #123). A supervisory act, like void. Someone who wrote the
/// report but may not reopen it asks instead (<c>RequestIncidentReopenCommand</c>, roadmap 1.1 PR 8); a reopen in one
/// step ends a request still waiting.
/// Who may reopen is whoever holds <c>incident.reopen</c> in the agency: Supervisor and Admin by default, and
/// each agency can change that on the Roles page (roadmap 1.3), rather than through a one-off setting.
/// </summary>
[RequiresPermission(Permissions.IncidentReopen)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record ReopenIncidentCommand(Guid IncidentId, string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}
