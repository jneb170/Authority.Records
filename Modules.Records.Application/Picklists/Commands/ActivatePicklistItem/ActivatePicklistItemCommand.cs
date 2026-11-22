using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.ActivatePicklistItem;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record ActivatePicklistItemCommand(Guid ItemId) : IRequest;
