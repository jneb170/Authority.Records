using FluentValidation;
using Modules.Records.Application.Common.Paging;

namespace Modules.Records.Application.Names.Queries.GetNamesPage;

public sealed class GetNamesPageQueryValidator : AbstractValidator<GetNamesPageQuery>
{
    public GetNamesPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField)
            .Must(NameListSortFields.All.Contains)
            .WithMessage("Unknown sort column.");
        RuleFor(x => x.Criteria!.NameContains).MaximumLength(100).When(x => x.Criteria is not null);
    }
}
