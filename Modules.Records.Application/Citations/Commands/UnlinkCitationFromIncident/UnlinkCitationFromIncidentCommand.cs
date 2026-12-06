using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;

[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record UnlinkCitationFromIncidentCommand(
    Guid CitationId,
    Guid IncidentId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Citation(CitationId), RecordTarget.Incident(IncidentId)];
}
