using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;

[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.PicklistItem, SubjectKey = nameof(ItemId))]
public sealed record DeactivatePicklistItemCommand(Guid ItemId) : IRequest;
