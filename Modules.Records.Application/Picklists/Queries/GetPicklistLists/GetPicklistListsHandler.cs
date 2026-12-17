using MediatR;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Picklists.Queries.GetPicklistLists;

public sealed class GetPicklistListsHandler : IRequestHandler<GetPicklistListsQuery, IReadOnlyList<PicklistListDto>>
{
    public Task<IReadOnlyList<PicklistListDto>> Handle(GetPicklistListsQuery request, CancellationToken cancellationToken)
    {
        IReadOnlyList<PicklistListDto> lists = PicklistTypes.All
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
                    ncic is null ? null : new PicklistNcicTableDto(ncic.NcicField, ncic.Title, ncic.Codes.Count, NcicCodeTables.SourceSummary));
            })
            .OrderBy(l => PicklistAdminMetadata.GetGroupOrder(l.GroupKey))
            .ThenBy(l => l.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Task.FromResult(lists);
    }
}
