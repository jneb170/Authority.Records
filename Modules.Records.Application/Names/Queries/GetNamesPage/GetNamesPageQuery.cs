using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Queries.SearchNames;

namespace Modules.Records.Application.Names.Queries.GetNamesPage;

/// <summary>
/// One page of the jurisdiction's Master Name Index for the Names list, filtered, sorted and
/// paged in the database (issue #130). Merged-away names are left out, as on the unpaged queries.
/// Ties in the chosen sort are broken by record number, then id, so pages never overlap.
/// </summary>
[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.List)]
public sealed record GetNamesPageQuery(
    NameSearchCriteria? Criteria = null,
    [property: AuditKeep] string SortField = NameListSortFields.RecordNumber,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<NameDto>>;

/// <summary>The columns the Names list sorts by. The values match the list's column keys.</summary>
public static class NameListSortFields
{
    public const string RecordNumber = "num";
    public const string NameType = "type";
    public const string LastName = "lastname";
    public const string FirstName = "firstname";
    public const string DateOfBirth = "dob";
    /// <summary>Age ascending is date of birth descending (youngest first).</summary>
    public const string Age = "age";

    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal) { RecordNumber, NameType, LastName, FirstName, DateOfBirth, Age };
}
