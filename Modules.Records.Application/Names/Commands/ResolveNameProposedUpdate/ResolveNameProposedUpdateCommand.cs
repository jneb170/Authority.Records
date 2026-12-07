using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.ResolveNameProposedUpdate;

/// <summary>
/// Closes a proposed update on a name record. <paramref name="Applied"/> true records that its
/// details were copied into the record and saved: the copy itself goes through the name's normal
/// edit, so the sender must hold the name's lock. False dismisses it, leaving the record as it is.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.NameProposedUpdate, SubjectKey = nameof(ProposalId))]
public sealed record ResolveNameProposedUpdateCommand(Guid ProposalId, bool Applied) : IRequest;
