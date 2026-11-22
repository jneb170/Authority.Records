using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.AcquireNameLock;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record AcquireNameLockCommand(Guid NameId) : IRequest;
