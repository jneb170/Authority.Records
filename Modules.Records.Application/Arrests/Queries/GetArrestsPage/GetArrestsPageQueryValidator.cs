using FluentValidation;
using Modules.Records.Application.Common.Paging;

namespace Modules.Records.Application.Arrests.Queries.GetArrestsPage;

public sealed class GetArrestsPageQueryValidator : AbstractValidator<GetArrestsPageQuery>
{
    public GetArrestsPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField)
            .Must(ArrestListSortFields.All.Contains)
            .WithMessage("Unknown sort column.");
        RuleFor(x => x.SuspectContains).MaximumLength(100);
        RuleFor(x => x.StatusContains).MaximumLength(50);
    }
}
