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
    [InlineData("70003", "FieldContact")]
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
    [InlineData("FieldContacts")]
    [InlineData("Warrant")] // not a group of the box (owner decision Q2)
    public void A_kind_not_one_of_the_ten_is_refused(string kind) =>
        Assert.Contains(Validator.Validate(new SearchAllQuery("Smith", kind)).Errors, e => e.PropertyName == nameof(SearchAllQuery.Kind));

    [Theory]
    [InlineData(0, 25)]
    [InlineData(1, 0)]
    [InlineData(1, 201)]
    public void Paging_outside_the_list_rules_is_refused(int page, int size) =>
        Assert.False(Validator.Validate(new SearchAllQuery("Smith", null, page, size)).IsValid);

    [Theory]
    [InlineData("School", null, false)]
    [InlineData("school", "Organization", false)]
    [InlineData(null, "Organization", true)]
    [InlineData(null, null, true)]
    public void An_organization_type_or_not_recorded_with_the_organization_kind_or_none_is_accepted(string? type, string? kind, bool notRecorded) =>
        Assert.True(Validator.Validate(new SearchAllQuery("Plano", kind, 1, 25, type, notRecorded)).IsValid);

    [Theory]
    [InlineData("Gang")]
    [InlineData("Financial Institution")]
    [InlineData("none")]
    public void An_organization_type_not_one_of_the_codes_is_refused(string type) =>
        Assert.Contains(Validator.Validate(new SearchAllQuery("Plano", SearchKinds.Organization, 1, 25, type)).Errors,
            e => e.PropertyName == nameof(SearchAllQuery.OrganizationType));

    [Fact]
    public void A_type_and_not_recorded_together_are_refused() =>
        Assert.Contains(Validator.Validate(new SearchAllQuery("Plano", SearchKinds.Organization, 1, 25, "School", true)).Errors,
            e => e.PropertyName == nameof(SearchAllQuery.OrganizationTypeNotRecorded));

    [Theory]
    [InlineData("Person", "School", false)]
    [InlineData("Location", null, true)]
    public void The_type_filter_with_another_kind_is_refused_since_it_narrows_organizations_alone(string kind, string? type, bool notRecorded) =>
        Assert.Contains(Validator.Validate(new SearchAllQuery("Plano", kind, 1, 25, type, notRecorded)).Errors,
            e => e.PropertyName == nameof(SearchAllQuery.Kind));

    [Fact]
    public void Every_kind_is_one_the_audit_can_name() =>
        Assert.All(SearchKinds.All, kind => Assert.False(string.IsNullOrEmpty(SearchKinds.AuditSubjectType(kind))));
}
