using Modules.Records.Application.Names.Organizations;
using FluentValidation;
using Modules.Records.Application.Names.Matching;

namespace Modules.Records.Application.Names.Queries.SearchNames;

/// <summary>
/// The name term's limits, as the Names list's (<c>GetNamesPageQueryValidator</c>): each word of it is a union of index
/// reads (roadmap 1.14, A2), so its length and words are bounded.
/// </summary>
public sealed class SearchNamesQueryValidator : AbstractValidator<SearchNamesQuery>
{
    public SearchNamesQueryValidator()
    {
        RuleFor(x => x.NameContains).MaximumLength(100)
            .Must(t => NameSearchTerm.WordCount(t) <= NameSearchTerm.MaxWords)
            .WithMessage($"Enter at most {NameSearchTerm.MaxWords} words.");
        RuleFor(x => x.OrganizationType).OrganizationType();
        RuleFor(x => x.IdentifierValue).OrganizationIdentifierValue();
    }
}
