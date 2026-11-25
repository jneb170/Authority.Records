using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;

[RequiresPermission(Permissions.RecordsWrite)]
public sealed record AcquireNarrativeLockCommand(Guid NarrativeId) : IRequest;
