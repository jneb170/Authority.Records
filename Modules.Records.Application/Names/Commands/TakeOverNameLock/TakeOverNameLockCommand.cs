using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.TakeOverNameLock;

/// <summary>
/// Takes over the live lock another user holds on a name record, with a reason (issue #127).
/// The record writers' role check runs here; who may take over is the agency's
/// <c>LockTakeoverRoles</c> setting, which the handler enforces.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
/// <param name="ExpectedHolderUserId">The holder the caller was shown, if any: the takeover is refused as a
/// conflict when someone else holds the lock by then (1.25 PR 7).</param>
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record TakeOverNameLockCommand(Guid NameId, string Reason, Guid? ExpectedHolderUserId = null) : IRequest;
