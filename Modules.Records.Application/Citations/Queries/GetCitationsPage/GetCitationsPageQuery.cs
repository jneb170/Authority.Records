using Modules.Records.Application.Abstractions.Audit;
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
/// <param name="NeedsCorrection">
/// Only issued citations that lack an element the law requires (or whose appearance is not after the
/// issue time): the ones that print "DRAFT - NOT VALID". The same check the citation page and the PDF
/// use (<c>GetCitationIssueProblemsQuery</c>), run in the database. Combined with the other filters.
/// </param>
/// <param name="CitationNumber">
/// Contained in the citation number, ignoring case. The citation whose number it is comes first, then numbers that
/// start with it, ahead of the chosen sort, so the number a person was given is not pushed off the first page.
/// </param>
/// <param name="StopDataMissing">
/// Only citations that came from a motor vehicle stop and have no stop data recorded (roadmap 1.17, A4); none in an agency that
/// records no stop data here.
/// </param>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.List)]
public sealed record GetCitationsPageQuery(
    [property: AuditRedact(AuditMask.FreeText)] string? DescriptionContains = null,
    DateTime? IssuedFrom = null,
    DateTime? IssuedTo = null,
    bool? IsIssued = null,
    [property: AuditKeep] string SortField = CitationListSortFields.RecordNumber,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize,
    bool NeedsCorrection = false,
    [property: AuditRedact(AuditMask.FreeText)] string? CitationNumber = null,
    bool StopDataMissing = false)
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
