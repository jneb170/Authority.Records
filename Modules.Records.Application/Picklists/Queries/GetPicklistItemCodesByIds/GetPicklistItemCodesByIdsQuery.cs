using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Picklists.Queries.GetPicklistItemCodesByIds;

/// <summary>
/// The codes (<c>PicklistItem.Value</c>) of known picklist items in the jurisdiction, by id: for a rule that reads a code
/// rather than the label an agency may have changed, such as the race-or-ethnicity category the Texas citation prints
/// (<see cref="Modules.Records.Domain.Common.CitationRaceOrEthnicity"/>). An id that names no item is left out.
/// </summary>
[RequiresPermission(Permissions.PicklistRead)]
[Audited(AuditKind.Reference)]
public sealed record GetPicklistItemCodesByIdsQuery(IReadOnlyList<Guid> Ids) : IRequest<Dictionary<Guid, string>>;

public sealed class GetPicklistItemCodesByIdsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    : IRequestHandler<GetPicklistItemCodesByIdsQuery, Dictionary<Guid, string>>
{
    public async Task<Dictionary<Guid, string>> Handle(GetPicklistItemCodesByIdsQuery request, CancellationToken cancellationToken)
    {
        if (request.Ids.Count == 0) return [];

        var jurisdictionId = tenantProvider.GetJurisdictionId();
        return await dbContext.PicklistItems.AsNoTracking()
            .Where(p => p.JurisdictionId == jurisdictionId && request.Ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Value, cancellationToken);
    }
}
