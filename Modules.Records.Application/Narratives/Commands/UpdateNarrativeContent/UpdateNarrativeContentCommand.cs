using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;

/// <summary>
/// Saves a narrative's title and text and, where <paramref name="ChangeKind"/> says so, its kind (post-MVP item 12). The kind is
/// content as the title is: it needs the narrative's lock, is refused under review or after approval with the rest of the report,
/// and is its own entry in the trail. A request that does not say so leaves the kind as it is, so a client written before kinds
/// existed never clears one.
/// </summary>
/// <param name="KindId">An active item of the owner's agency's Narrative Kind list, the one it has, or null for none. Read only with <paramref name="ChangeKind"/>.</param>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Narrative, SubjectKey = nameof(NarrativeId))]
public sealed record UpdateNarrativeContentCommand(
    Guid NarrativeId,
    string Title,
    string Content,
    // 1.25 PR 5: the version of the narrative the screen read; a save over a newer one is refused. Required by the validator
    // (RecordVersionRules, 1.25 cleanup B).
    Guid? ExpectedVersion = null,
    Guid? KindId = null,
    bool ChangeKind = false) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Narrative(NarrativeId)];
}
