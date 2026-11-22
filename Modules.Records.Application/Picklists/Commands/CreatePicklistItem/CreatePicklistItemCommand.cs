using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.CreatePicklistItem;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record CreatePicklistItemCommand(
    string PicklistType,
    string Value,
    string Label,
    int    SortOrder) : IRequest<Guid>;
