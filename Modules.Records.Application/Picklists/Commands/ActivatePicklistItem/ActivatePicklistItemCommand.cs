using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.ActivatePicklistItem;

[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record ActivatePicklistItemCommand(Guid ItemId) : IRequest;
