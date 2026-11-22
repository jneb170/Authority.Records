using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.SoftDeleteName;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record SoftDeleteNameCommand(Guid NameId) : IRequest;
