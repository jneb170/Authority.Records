using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Queries.GetPicklistItemsByIds;

/// <summary>Efficiently fetches a dictionary of Id → Label for a set of known picklist item IDs.</summary>
[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetPicklistItemsByIdsQuery(IReadOnlyList<Guid> Ids)
    : IRequest<Dictionary<Guid, string>>;
