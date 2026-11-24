using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Citations.Queries.GetCitationsPage;

/// <summary>
/// One page of the active agency's citations for the Citations list, filtered, sorted and paged
/// in the database (issue #130). Ties in the chosen sort are broken by record number, then id.
/// </summary>
/// <param name="DescriptionContains">Case-insensitive contains on the description.</param>
/// <param name="IssuedFrom">Citations dated on or after this date (the time of day is ignored).</param>
/// <param name="IssuedTo">Citations dated on or before this date (the whole day is included).</param>
/// <param name="IsIssued">Only issued (true) or only not yet issued (false) citations; null for both.</param>
[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetCitationsPageQuery(
    string? DescriptionContains = null,
    DateTime? IssuedFrom = null,
    DateTime? IssuedTo = null,
    bool? IsIssued = null,
    string SortField = CitationListSortFields.RecordNumber,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<CitationDto>>;

/// <summary>The columns the Citations list sorts by. The values match the list's column keys.</summary>
public static class CitationListSortFields
{
    public const string RecordNumber = "num";
    public const string CitationNum = "citationnum";
    public const string Description = "description";
    public const string IssueDate = "issuedate";
    public const string Issued = "issued";

    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal) { RecordNumber, CitationNum, Description, IssueDate, Issued };
}
