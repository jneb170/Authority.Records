using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.AcquireNameLock;

[RequiresPermission(Permissions.NameWrite)]
public sealed record AcquireNameLockCommand(Guid NameId) : IRequest;
