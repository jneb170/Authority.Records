using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.CreatePicklistItem;

[RequiresPermission(Permissions.AdminPicklists)]
public sealed record CreatePicklistItemCommand(
    string PicklistType,
    string Value,
    string Label,
    int    SortOrder) : IRequest<Guid>;
