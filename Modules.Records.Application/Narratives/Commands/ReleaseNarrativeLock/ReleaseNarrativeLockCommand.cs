using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;

[RequiresPermission(Permissions.RecordsWrite)]
public sealed record ReleaseNarrativeLockCommand(Guid NarrativeId) : IRequest;
