using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.RestoreName;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record RestoreNameCommand(Guid NameId) : IRequest;
