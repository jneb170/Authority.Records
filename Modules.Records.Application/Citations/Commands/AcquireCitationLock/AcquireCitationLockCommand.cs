using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.AcquireCitationLock;

[RequiresPermission(Permissions.CitationWrite)]
public sealed record AcquireCitationLockCommand(Guid CitationId) : IRequest;
