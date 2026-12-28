using FluentValidation;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Names.Organizations;

namespace Modules.Records.Application.Search;

/// <summary>
/// The limits of a search (roadmap 1.14, D3, A5): the term's length, words and letters, the kind, the paging, and the
/// organization type filter (PR 6).
/// </summary>
public sealed class SearchAllQueryValidator : AbstractValidator<SearchAllQuery>
{
    public SearchAllQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Term)
            .Custom((term, context) =>
            {
                if (SearchTermReader.Refusal(term) is { } refusal)
                    context.AddFailure(nameof(SearchAllQuery.Term), refusal);
            });
        RuleFor(x => x.Kind)
            .Must(kind => kind is null || SearchKinds.IsKnown(kind))
            .WithMessage($"Kind must be one of {string.Join(", ", SearchKinds.All)}.");

        // The organization type filter (1.14 PR 6): a type, or "not recorded", never both; and only where the organizations
        // group is searched, since it narrows that group alone and another kind's search would ignore it.
        RuleFor(x => x.OrganizationType).OrganizationType();
        RuleFor(x => x.OrganizationTypeNotRecorded)
            .Must((query, notRecorded) => !notRecorded || string.IsNullOrWhiteSpace(query.OrganizationType))
            .WithMessage("Choose an organization type or organizations whose type is not recorded, not both.");
        RuleFor(x => x.Kind)
            .Must(kind => kind is null || kind == SearchKinds.Organization)
            .When(x => !string.IsNullOrWhiteSpace(x.OrganizationType) || x.OrganizationTypeNotRecorded)
            .WithMessage($"An organization type narrows the {SearchKinds.Organization} kind only.");
    }
}
