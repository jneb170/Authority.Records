using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Queries.GetPicklistItemsByIds;

/// <summary>Efficiently fetches a dictionary of Id → Label for a set of known picklist item IDs.</summary>
[RequiresPermission(Permissions.PicklistRead)]
[Audited(AuditKind.Reference)]
public sealed record GetPicklistItemsByIdsQuery(IReadOnlyList<Guid> Ids)
    : IRequest<Dictionary<Guid, string>>;
