using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;

[RequiresPermission(Permissions.ArrestWrite)]
public sealed record ReleaseArrestLockCommand(Guid ArrestId) : IRequest;
