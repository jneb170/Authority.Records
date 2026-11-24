using FluentValidation;
using Modules.Records.Application.Common.Paging;

namespace Modules.Records.Application.Citations.Queries.GetCitationsPage;

public sealed class GetCitationsPageQueryValidator : AbstractValidator<GetCitationsPageQuery>
{
    public GetCitationsPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField)
            .Must(CitationListSortFields.All.Contains)
            .WithMessage("Unknown sort column.");
        RuleFor(x => x.DescriptionContains).MaximumLength(200);
    }
}
