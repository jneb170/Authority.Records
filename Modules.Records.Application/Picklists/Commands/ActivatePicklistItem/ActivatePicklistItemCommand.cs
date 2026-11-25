using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.ActivatePicklistItem;

[RequiresPermission(Permissions.AdminPicklists)]
public sealed record ActivatePicklistItemCommand(Guid ItemId) : IRequest;
