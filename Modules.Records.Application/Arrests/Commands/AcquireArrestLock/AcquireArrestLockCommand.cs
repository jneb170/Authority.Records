using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.AcquireArrestLock;

[RequiresPermission(Permissions.ArrestWrite)]
public sealed record AcquireArrestLockCommand(Guid ArrestId) : IRequest;
