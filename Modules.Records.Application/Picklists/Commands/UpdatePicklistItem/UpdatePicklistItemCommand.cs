using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.UpdatePicklistItem;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record UpdatePicklistItemCommand(
    Guid   ItemId,
    string Label,
    int    SortOrder) : IRequest;
