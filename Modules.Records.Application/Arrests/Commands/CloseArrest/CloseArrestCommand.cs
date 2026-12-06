using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.CloseArrest;

[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record CloseArrestCommand(Guid ArrestId, bool Force = false) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}
