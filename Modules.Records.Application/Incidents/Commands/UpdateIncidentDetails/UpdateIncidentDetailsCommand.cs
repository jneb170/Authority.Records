using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Domain.ValueObjects;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;

[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record UpdateIncidentDetailsCommand(
    Guid            IncidentId,
    IncidentDetails Details,
    Guid?           LocationId  = null,
    DateTime?       OccurredOn  = null,
    // #134: the zone the screen converted OccurredOn with; see SaveIncidentPageCommand.OccurredOnTimeZoneId.
    string?         OccurredOnTimeZoneId = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}
