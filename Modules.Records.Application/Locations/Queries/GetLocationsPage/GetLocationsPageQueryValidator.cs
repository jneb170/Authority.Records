using FluentValidation;
using Modules.Records.Application.Common.Paging;

namespace Modules.Records.Application.Locations.Queries.GetLocationsPage;

public sealed class GetLocationsPageQueryValidator : AbstractValidator<GetLocationsPageQuery>
{
    public GetLocationsPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField)
            .Must(LocationListSortFields.All.Contains)
            .WithMessage("Unknown sort column.");
        RuleFor(x => x.AddressContains).MaximumLength(200);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.Zip).MaximumLength(10);
        RuleFor(x => x.CommonPlaceName).MaximumLength(200);
    }
}
