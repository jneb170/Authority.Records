using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Incidents.Queries.SearchIncidents;

namespace Modules.Records.Application.Tests.Incidents;

/// <summary>
/// The incident search is paged like the Incidents list: the same default and maximum page size, so neither the
/// search modal nor an API client can ask for every incident in the agency at once.
/// </summary>
public sealed class SearchIncidentsQueryValidatorTests
{
    private readonly SearchIncidentsQueryValidator _validator = new();

    [Fact]
    public void Default_IsTheFirstPageAtTheListsDefaultSize()
    {
        var query = new SearchIncidentsQuery("theft");

        Assert.Equal(1, query.PageNumber);
        Assert.Equal(ListPaging.DefaultPageSize, query.PageSize);
        Assert.True(_validator.Validate(query).IsValid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyTerm_IsAllowed(string? term) =>
        Assert.True(_validator.Validate(new SearchIncidentsQuery(term)).IsValid);

    [Theory]
    [InlineData(1)]
    [InlineData(ListPaging.MaxPageSize)]
    public void PageSize_WithinTheListsLimit_IsAllowed(int pageSize) =>
        Assert.True(_validator.Validate(new SearchIncidentsQuery("x", PageSize: pageSize)).IsValid);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(ListPaging.MaxPageSize + 1)]
    [InlineData(int.MaxValue)]
    public void PageSize_OutsideTheListsLimit_IsRefused(int pageSize)
    {
        var result = _validator.Validate(new SearchIncidentsQuery("x", PageSize: pageSize));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(SearchIncidentsQuery.PageSize));
    }

    [Fact]
    public void PageNumber_BelowOne_IsRefused()
    {
        var result = _validator.Validate(new SearchIncidentsQuery("x", PageNumber: 0));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(SearchIncidentsQuery.PageNumber));
    }

    [Fact]
    public void Term_LongerThanTheLimit_IsRefused()
    {
        Assert.True(_validator.Validate(new SearchIncidentsQuery(new string('x', SearchIncidentsQueryValidator.MaxTermLength))).IsValid);

        var result = _validator.Validate(new SearchIncidentsQuery(new string('x', SearchIncidentsQueryValidator.MaxTermLength + 1)));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(SearchIncidentsQuery.Term));
    }
}
