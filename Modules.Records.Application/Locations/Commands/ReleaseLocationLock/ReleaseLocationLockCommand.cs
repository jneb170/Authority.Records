using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.ReleaseLocationLock;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record ReleaseLocationLockCommand(Guid LocationId) : IRequest;
