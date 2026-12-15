using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;

[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Narrative, SubjectKey = nameof(NarrativeId))]
public sealed record UpdateNarrativeContentCommand(
    Guid NarrativeId,
    string Title,
    string Content,
    // 1.25 PR 5: the version of the narrative the screen read; a save over a newer one is refused. Required by the validator
    // (RecordVersionRules, 1.25 cleanup B).
    Guid? ExpectedVersion = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Narrative(NarrativeId)];
}
