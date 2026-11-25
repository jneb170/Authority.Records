using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.ReleaseNameLock;

[RequiresPermission(Permissions.NameWrite)]
public sealed record ReleaseNameLockCommand(Guid NameId) : IRequest;
