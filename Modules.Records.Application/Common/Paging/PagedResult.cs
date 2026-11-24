namespace Modules.Records.Application.Common.Paging;

/// <summary>
/// One page of a list query: the rows on the page and how many rows match in all, so a list
/// page holds only what it shows instead of every record (issue #130).
/// </summary>
/// <param name="Items">The rows on this page, in the query's order.</param>
/// <param name="TotalCount">Every row matching the query's filters, across all pages.</param>
/// <param name="PageNumber">The page returned (1-based). A request past the last page returns the last page.</param>
/// <param name="PageSize">Rows per page.</param>
public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int TotalCount,
    int PageNumber,
    int PageSize)
{
    public int TotalPages => TotalCount == 0 ? 1 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    /// <summary>1-based position of the first row on this page, or 0 when there are none.</summary>
    public int FirstItemNumber => TotalCount == 0 ? 0 : ((PageNumber - 1) * PageSize) + 1;

    /// <summary>1-based position of the last row on this page, or 0 when there are none.</summary>
    public int LastItemNumber => TotalCount == 0 ? 0 : FirstItemNumber + Items.Count - 1;
}
