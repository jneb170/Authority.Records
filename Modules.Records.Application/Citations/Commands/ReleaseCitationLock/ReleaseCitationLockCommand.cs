using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.ReleaseCitationLock;

[RequiresPermission(Permissions.CitationWrite)]
public sealed record ReleaseCitationLockCommand(Guid CitationId) : IRequest;
