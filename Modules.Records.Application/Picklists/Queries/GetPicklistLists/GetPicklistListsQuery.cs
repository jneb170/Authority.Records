using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Picklists.Queries.GetPicklistLists;

/// <summary>
/// Every picklist type as the Picklists screen lists it (classic retirement B5): its name, description and group
/// (<see cref="PicklistAdminMetadata"/>), and the NCIC code table that can be loaded into it, if any. In group order, then
/// by name. The same for every agency of a region (fixed reference data, and which lists the region publishes and has locked)
/// but for the default items the agency's own list lacks.
/// </summary>
[RequiresPermission(Permissions.PicklistRead)]
[Audited(AuditKind.Reference)]
public sealed record GetPicklistListsQuery : IRequest<IReadOnlyList<PicklistListDto>>;

/// <summary>One picklist type on the Picklists screen.</summary>
/// <param name="Type">The type key (<see cref="PicklistTypes"/>), as the picklist routes take it.</param>
/// <param name="GroupKey">The group's key, stable: <c>records</c>, <c>mni</c>, <c>mli</c> and so on.</param>
/// <param name="GroupTag">A short tag for the group, such as MNI.</param>
/// <param name="NcicTable">The NCIC code table that can be loaded into it, or null when there is none.</param>
/// <param name="FromRegion">Whether the agency's region publishes the list to its agencies (roadmap 3.11, D31).</param>
/// <param name="RegionLocked">Whether the region has locked it, so no agency changes its items.</param>
/// <param name="MissingDefaults">The default items the agency's list lacks and its administrator may add (<see cref="MissingPicklistDefaults"/>); empty for most lists.</param>
public sealed record PicklistListDto(
    string Type,
    string DisplayName,
    string Description,
    string GroupKey,
    string GroupName,
    string GroupDescription,
    string GroupTag,
    PicklistNcicTableDto? NcicTable,
    bool FromRegion,
    bool RegionLocked,
    IReadOnlyList<PicklistDefaultDto> MissingDefaults);

/// <summary>An NCIC code table built into the application (<see cref="NcicCodeTables"/>).</summary>
/// <param name="Field">The NCIC field, such as VMA.</param>
/// <param name="Title">The table's name as the NCIC Code Manual gives it.</param>
/// <param name="CodeCount">How many codes the table holds.</param>
/// <param name="Source">Where the codes come from, in a few words (<see cref="NcicCodeTables.SourceSummary"/>).</param>
public sealed record PicklistNcicTableDto(string Field, string Title, int CodeCount, string Source);
