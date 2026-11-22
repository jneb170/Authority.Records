using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record DeactivatePicklistItemCommand(Guid ItemId) : IRequest;
