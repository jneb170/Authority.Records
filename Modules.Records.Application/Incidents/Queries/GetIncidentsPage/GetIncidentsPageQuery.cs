using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentsPage;

/// <summary>
/// One page of the active agency's current (not deleted) incidents for the Incidents list,
/// filtered, sorted and paged in the database (issue #130). Ties in the chosen sort are broken
/// by record number, then id. Archived reports are left out unless the status filter asks for
/// them (issue #123); the result says how many the other filters would also have listed.
/// </summary>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.List)]
public sealed record GetIncidentsPageQuery(
    IncidentListFilter? Filter = null,
    [property: AuditKeep] string SortField = IncidentListSortFields.Created,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize)
    : IRequest<IncidentsPage>
{
    /// <summary>
    /// For the list export, which substitutes victim pseudonyms itself: the descriptions as recorded (roadmap 1.27). Which
    /// incidents are listed, and their order, are the caller's either way. Not settable from outside the application.
    /// </summary>
    internal bool AsRecorded { get; init; }
}

/// <summary>
/// The same page over the agency's soft-deleted incidents, so a supervisor can find a deleted
/// draft to restore (issue #122). Limited to the roles that can restore.
/// </summary>
[ScopeCheckedInHandler("Lists only the deleted incidents the user's incident.delete scope covers.")]
[RequiresPermission(Permissions.IncidentDelete)]
[Audited(AuditKind.List)]
public sealed record GetDeletedIncidentsPageQuery(
    IncidentListFilter? Filter = null,
    [property: AuditKeep] string SortField = IncidentListSortFields.Created,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize)
    : IRequest<IncidentsPage>;

/// <summary>The Incidents list filters. Every filter is optional.</summary>
/// <param name="IncidentNumContains">Case-insensitive contains on the incident number.</param>
/// <param name="StatusContains">
/// Case-insensitive contains on the status. Three or more letters that start "Archived" also
/// list archived reports, which are otherwise left out.
/// </param>
/// <param name="CreatedFrom">Incidents created on or after this date (the time of day is ignored).</param>
/// <param name="CreatedTo">Incidents created on or before this date (the whole day is included).</param>
public sealed record IncidentListFilter(
    [property: AuditRedact(AuditMask.FreeText)] string? IncidentNumContains = null,
    [property: AuditRedact(AuditMask.FreeText)] string? StatusContains = null,
    DateTime? CreatedFrom = null,
    DateTime? CreatedTo = null)
{
    /// <summary>
    /// Archived reports are final and leave the working list (issue #123). Filtering the status
    /// for "Archived" (at least "arc") brings them back.
    /// </summary>
    public bool IncludesArchived =>
        StatusContains?.Trim() is { Length: >= 3 } status &&
        nameof(RecordStatus.Archived).StartsWith(status, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A page of incidents, and how many archived reports the filters left out.</summary>
/// <param name="Page">The incidents on this page and the total that match.</param>
/// <param name="HiddenArchivedCount">
/// Archived reports that match the other filters but are left out because the status filter
/// doesn't ask for them. Zero when it does.
/// </param>
public sealed record IncidentsPage(PagedResult<IncidentDto> Page, int HiddenArchivedCount) : IAuditSubjects
{
    /// <summary>The incidents on this page, for the audit row of the search or list that returned them (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Page.Items.Select(i => i.GetAuditSubject());
}

/// <summary>The columns the Incidents list sorts by. The values match the list's column keys.</summary>
public static class IncidentListSortFields
{
    public const string RecordNumber = "id";
    public const string IncidentNum = "incident";
    public const string Description = "description";
    public const string Status = "status";
    public const string Arrests = "arrests";
    public const string Created = "created";

    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal) { RecordNumber, IncidentNum, Description, Status, Arrests, Created };
}
