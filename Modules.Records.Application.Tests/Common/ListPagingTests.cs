using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;

namespace Modules.Records.Application.Tests.Common;

/// <summary>Paging arithmetic and the paged list validators (issue #130).</summary>
public sealed class ListPagingTests
{
    [Theory]
    [InlineData(0, 50, 1, 1, 0, 0)]
    [InlineData(1, 50, 1, 1, 1, 1)]
    [InlineData(50, 50, 1, 1, 1, 50)]
    [InlineData(51, 50, 2, 2, 51, 51)]
    [InlineData(515, 50, 11, 11, 501, 515)]
    public void PagedResult_ComputesPagesAndTheShownRange(int total, int size, int page, int expectedPages, int expectedFirst, int expectedLast)
    {
        var itemsOnPage = total == 0 ? 0 : Math.Min(size, total - ((page - 1) * size));
        var result = new PagedResult<int>(Enumerable.Range(0, itemsOnPage).ToList(), total, page, size);

        Assert.Equal(expectedPages, result.TotalPages);
        Assert.Equal(expectedFirst, result.FirstItemNumber);
        Assert.Equal(expectedLast, result.LastItemNumber);
    }

    [Fact]
    public void PageSizeOptions_IncludeTheDefault_AndStayWithinTheMaximum()
    {
        Assert.Contains(ListPaging.DefaultPageSize, ListPaging.PageSizeOptions);
        Assert.All(ListPaging.PageSizeOptions, size => Assert.InRange(size, 1, ListPaging.MaxPageSize));
    }

    [Fact]
    public void NamesPageValidator_AcceptsEveryListColumn()
    {
        var validator = new GetNamesPageQueryValidator();
        Assert.All(NameListSortFields.All, field =>
            Assert.True(validator.Validate(new GetNamesPageQuery(SortField: field)).IsValid, field));
    }

    [Fact]
    public void NamesPageValidator_RefusesAnOverlongNameSearch()
    {
        var query = new GetNamesPageQuery(Criteria: new NameSearchCriteria(NameContains: new string('x', 101)));
        Assert.False(new GetNamesPageQueryValidator().Validate(query).IsValid);
    }

    [Fact]
    public void ArrestsPageValidator_AcceptsEveryListColumn_AndRefusesBadPaging()
    {
        var validator = new GetArrestsPageQueryValidator();
        Assert.All(ArrestListSortFields.All, field =>
            Assert.True(validator.Validate(new GetArrestsPageQuery(SortField: field)).IsValid, field));

        Assert.False(validator.Validate(new GetArrestsPageQuery(PageNumber: 0)).IsValid);
        Assert.False(validator.Validate(new GetArrestsPageQuery(PageSize: ListPaging.MaxPageSize + 1)).IsValid);
    }
}
