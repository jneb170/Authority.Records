using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.RenewNarrativeLock;

[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Reference)]
public sealed record RenewNarrativeLockCommand(Guid NarrativeId) : IRequest;
