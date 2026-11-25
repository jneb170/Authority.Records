using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;

[RequiresPermission(Permissions.AdminPicklists)]
public sealed record DeactivatePicklistItemCommand(Guid ItemId) : IRequest;
