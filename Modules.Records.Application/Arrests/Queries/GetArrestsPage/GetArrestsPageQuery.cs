using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Arrests.Queries.GetArrestsPage;

/// <summary>
/// One page of the active agency's arrests for the Arrests list, filtered, sorted and paged in
/// the database (issue #130). Ties in the chosen sort are broken by record number, then id.
/// </summary>
/// <param name="SuspectContains">Case-insensitive contains on the linked name's last or business name, first name, or "Last, First".</param>
/// <param name="ArrestedFrom">Arrests on or after this date (the time of day is ignored).</param>
/// <param name="ArrestedTo">Arrests on or before this date (the whole day is included).</param>
/// <param name="StatusContains">Case-insensitive contains on the status.</param>
/// <param name="StopDataMissing">
/// Only arrests that came from a motor vehicle stop and have no stop data recorded (roadmap 1.17, A4); none in an agency that
/// records no stop data here.
/// </param>
/// <param name="TrackingMissing">
/// Only arrests that lack the state tracking number their charges need (<see cref="Tracking.ArrestsLackingNumber"/>); none in an agency
/// that sets no days to report an arrest.
/// </param>
/// <param name="MagistrateDue">
/// Only arrests of a person still held whom no magistrate has seen, within the agency's warning hours of its limit or past it
/// (<see cref="Custody.ArrestsHeld"/>); none in an agency that sets no such limit.
/// </param>
/// <param name="PastCustodyLimit">
/// Only arrests of a person still held past the magistrate limit or a release limit, or of a juvenile past the limit for the processing
/// office; none in an agency that sets none.
/// </param>
/// <param name="JuvenileDue">
/// Only arrests of a juvenile that need someone (post-MVP item 6): near the end of their time in the processing office or past it, with no
/// parent told in the agency's time, or near the day by which the case is referred or past it (<see cref="Custody.JuvenileCustody"/>).
/// </param>
[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.List)]
public sealed record GetArrestsPageQuery(
    [property: AuditRedact(AuditMask.FreeText)] string? SuspectContains = null,
    DateTime? ArrestedFrom = null,
    DateTime? ArrestedTo = null,
    [property: AuditRedact(AuditMask.FreeText)] string? StatusContains = null,
    [property: AuditKeep] string SortField = ArrestListSortFields.RecordNumber,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize,
    bool StopDataMissing = false,
    bool TrackingMissing = false,
    bool MagistrateDue = false,
    bool PastCustodyLimit = false,
    bool JuvenileDue = false)
    : IRequest<PagedResult<ArrestDto>>;

/// <summary>The columns the Arrests list sorts by. The values match the list's column keys.</summary>
public static class ArrestListSortFields
{
    public const string RecordNumber = "num";
    public const string ArrestNum = "arrestnum";
    public const string Suspect = "suspect";
    public const string ArrestedAt = "arrestedat";
    public const string Status = "status";

    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal) { RecordNumber, ArrestNum, Suspect, ArrestedAt, Status };
}
