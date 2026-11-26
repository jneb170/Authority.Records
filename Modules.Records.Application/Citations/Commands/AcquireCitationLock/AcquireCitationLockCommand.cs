using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.AcquireCitationLock;

[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record AcquireCitationLockCommand(Guid CitationId) : IRequest;
