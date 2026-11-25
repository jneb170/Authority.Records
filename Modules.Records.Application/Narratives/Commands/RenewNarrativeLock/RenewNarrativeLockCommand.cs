using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.RenewNarrativeLock;

[RequiresPermission(Permissions.RecordsWrite)]
public sealed record RenewNarrativeLockCommand(Guid NarrativeId) : IRequest;
