using System.Linq.Expressions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Modules.Records.Application.Common.Paging;

/// <summary>
/// Shared limits and helpers for paged list queries (issue #130). Page size is a per-user choice
/// from <see cref="PageSizeOptions"/>, not an agency setting: it changes how much one screen
/// shows, not what any record holds or who may see it.
/// </summary>
public static class ListPaging
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;

    /// <summary>The page sizes a list page offers.</summary>
    public static readonly IReadOnlyList<int> PageSizeOptions = [25, 50, 100];

    /// <summary>
    /// Counts <paramref name="orderedQuery"/>, then reads one page of it. A page number past the
    /// last page reads the last page, so deleting the only row on the last page still shows rows.
    /// The query must already be in a deterministic order (ending with a unique key), or rows
    /// can repeat or go missing between pages.
    /// </summary>
    public static async Task<(List<T> Items, int TotalCount, int PageNumber)> ReadPageAsync<T>(
        this IQueryable<T> orderedQuery,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var totalCount = await orderedQuery.CountAsync(cancellationToken);
        var lastPage = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        var page = Math.Clamp(pageNumber, 1, lastPage);

        var items = totalCount == 0
            ? []
            : await orderedQuery
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(cancellationToken);

        return (items, totalCount, page);
    }

    /// <summary>The rules every paged query shares: page from 1, size from 1 to <see cref="MaxPageSize"/>.</summary>
    public static void AddPagingRules<T>(
        this AbstractValidator<T> validator,
        Expression<Func<T, int>> pageNumber,
        Expression<Func<T, int>> pageSize)
    {
        validator.RuleFor(pageNumber).GreaterThanOrEqualTo(1);
        validator.RuleFor(pageSize).InclusiveBetween(1, MaxPageSize);
    }
}
