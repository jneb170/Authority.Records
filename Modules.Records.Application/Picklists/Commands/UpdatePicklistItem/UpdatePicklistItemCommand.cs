using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.UpdatePicklistItem;

[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record UpdatePicklistItemCommand(
    Guid   ItemId,
    string Label,
    int    SortOrder) : IRequest;
