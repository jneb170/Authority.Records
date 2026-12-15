using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.UpdatePicklistItem;

[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.PicklistItem, SubjectKey = nameof(ItemId))]
public sealed record UpdatePicklistItemCommand(
    Guid   ItemId,
    string Label,
    int    SortOrder) : IRequest;
