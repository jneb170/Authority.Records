using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.TakeOverNarrativeLock;

/// <summary>
/// Takes over the live lock another user holds on a narrative record, with a reason (issue #127).
/// The record writers' role check runs here; who may take over is the agency's
/// <c>LockTakeoverRoles</c> setting, which the handler enforces.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
/// <param name="ExpectedHolderUserId">The holder the caller was shown, if any: the takeover is refused as a
/// conflict when someone else holds the lock by then (1.25 PR 7).</param>
[Audited(AuditKind.Change, Subject = AuditSubjects.Narrative, SubjectKey = nameof(NarrativeId))]
public sealed record TakeOverNarrativeLockCommand(Guid NarrativeId, string Reason, Guid? ExpectedHolderUserId = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Narrative(NarrativeId)];
}
