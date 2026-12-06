using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;

/// <summary>
/// Takes over the live lock another user holds on an arrest record, with a reason (issue #127).
/// The record writers' role check runs here; who may take over is the agency's
/// <c>LockTakeoverRoles</c> setting, which the handler enforces.
/// </summary>
[RequiresPermission(Permissions.ArrestWrite)]
/// <param name="ExpectedHolderUserId">The holder the caller was shown, if any: the takeover is refused as a
/// conflict when someone else holds the lock by then (1.25 PR 7).</param>
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record TakeOverArrestLockCommand(Guid ArrestId, string Reason, Guid? ExpectedHolderUserId = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}
