using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;

[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record UnlinkArrestFromIncidentCommand(
    Guid ArrestId,
    Guid IncidentId) : IRequest, ITargetsRecords
{
    /// <summary>The arrest, which its permission's scope must cover, and the incident, which the user must be able to read (roadmap 1.3).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId), RecordTarget.LinkedIncident(IncidentId)];
}
