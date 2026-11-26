using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.TakeOverCitationLock;

/// <summary>
/// Takes over the live lock another user holds on a citation record, with a reason (issue #127).
/// The record writers' role check runs here; who may take over is the agency's
/// <c>LockTakeoverRoles</c> setting, which the handler enforces.
/// </summary>
[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record TakeOverCitationLockCommand(Guid CitationId, string Reason) : IRequest;
