using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Picklists.Queries.GetPicklistLists;

public sealed class GetPicklistListsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetPicklistListsQuery, IReadOnlyList<PicklistListDto>>
{
    public async Task<IReadOnlyList<PicklistListDto>> Handle(GetPicklistListsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var region = await db.JurisdictionPicklists.AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId)
            .ToDictionaryAsync(l => l.PicklistType, l => l.Locked, StringComparer.Ordinal, cancellationToken);
        var missing = new Dictionary<string, IReadOnlyList<PicklistDefaultDto>>(StringComparer.Ordinal);
        foreach (var type in MissingPicklistDefaults.Lists)
            missing[type] = await MissingPicklistDefaults.FindAsync(db, jurisdictionId, tenant.GetAgencyId(), type, cancellationToken);
        return PicklistTypes.All
            .Select(type =>
            {
                var group = PicklistAdminMetadata.GetGroupKey(type);
                var ncic = NcicCodeTables.For(type);
                return new PicklistListDto(
                    type,
                    PicklistAdminMetadata.GetDisplayName(type),
                    PicklistAdminMetadata.GetDescription(type),
                    group,
                    PicklistAdminMetadata.GetGroupName(group),
                    PicklistAdminMetadata.GetGroupDescription(group),
                    PicklistAdminMetadata.GetGroupTag(group),
                    ncic is null ? null : new PicklistNcicTableDto(ncic.NcicField, ncic.Title, ncic.Codes.Count, NcicCodeTables.SourceSummary),
                    FromRegion: region.ContainsKey(type),
                    RegionLocked: region.GetValueOrDefault(type),
                    MissingDefaults: missing.GetValueOrDefault(type, []));
            })
            .OrderBy(l => PicklistAdminMetadata.GetGroupOrder(l.GroupKey))
            .ThenBy(l => l.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
