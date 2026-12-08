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
    /// <summary>The citation, which its permission's scope must cover, and the incident, which the user must be able to read (roadmap 1.3).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Citation(CitationId), RecordTarget.LinkedIncident(IncidentId)];
}
