using Modules.Records.Application.Search;

namespace Modules.Records.Application.Tests.Search;

/// <summary>Roadmap 1.14, D1, D3 and A5: the request's limits.</summary>
public sealed class SearchAllQueryValidatorTests
{
    private static readonly SearchAllQueryValidator Validator = new();

    [Theory]
    [InlineData("Smith", null)]
    [InlineData("7", null)]
    [InlineData("26-004583", "Incident")]
    [InlineData("Vu T", "Person")]
    public void A_searchable_term_with_a_known_kind_or_none_is_accepted(string term, string? kind) =>
        Assert.True(Validator.Validate(new SearchAllQuery(term, kind)).IsValid);

    [Theory]
    [InlineData("Le")]
    [InlineData("a b c")]
    [InlineData("")]
    public void A_term_the_reader_refuses_fails_on_the_term(string term)
    {
        var result = Validator.Validate(new SearchAllQuery(term));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(SearchAllQuery.Term) && e.ErrorMessage == SearchTermReader.Refusal(term));
    }

    [Theory]
    [InlineData("Persons")]
    [InlineData("person")]
    [InlineData("Warrant")] // not a group of the box (owner decision Q2)
    public void A_kind_not_one_of_the_nine_is_refused(string kind) =>
        Assert.Contains(Validator.Validate(new SearchAllQuery("Smith", kind)).Errors, e => e.PropertyName == nameof(SearchAllQuery.Kind));

    [Theory]
    [InlineData(0, 25)]
    [InlineData(1, 0)]
    [InlineData(1, 201)]
    public void Paging_outside_the_list_rules_is_refused(int page, int size) =>
        Assert.False(Validator.Validate(new SearchAllQuery("Smith", null, page, size)).IsValid);

    [Fact]
    public void Every_kind_is_one_the_audit_can_name() =>
        Assert.All(SearchKinds.All, kind => Assert.False(string.IsNullOrEmpty(SearchKinds.AuditSubjectType(kind))));
}
