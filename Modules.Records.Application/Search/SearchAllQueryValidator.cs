using FluentValidation;
using Modules.Records.Application.Common.Paging;

namespace Modules.Records.Application.Search;

/// <summary>The limits of a search (roadmap 1.14, D3, A5): the term's length, words and letters, the kind, and the paging.</summary>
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
    }
}
