using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.ReleaseNameLock;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record ReleaseNameLockCommand(Guid NameId) : IRequest;
