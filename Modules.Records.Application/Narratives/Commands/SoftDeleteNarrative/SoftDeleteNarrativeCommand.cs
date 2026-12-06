using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;

[RequiresPermission(Permissions.RecordsDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Narrative, SubjectKey = nameof(NarrativeId))]
public sealed record SoftDeleteNarrativeCommand(Guid NarrativeId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Narrative(NarrativeId)];
}
