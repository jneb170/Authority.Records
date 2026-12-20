using Modules.Records.Application.Names.Organizations;
using FluentValidation;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Queries.SearchNames;

namespace Modules.Records.Application.Names.Queries.GetNamesPage;

public sealed class GetNamesPageQueryValidator : AbstractValidator<GetNamesPageQuery>
{
    public GetNamesPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField)
            .Must(NameListSortFields.All.Contains)
            .WithMessage("Unknown sort column.");
        RuleFor(x => x.Criteria!.NameContains).MaximumLength(100)
            .Must(t => NameSearchTerm.WordCount(t) <= NameSearchTerm.MaxWords)
            .WithMessage($"Enter at most {NameSearchTerm.MaxWords} words.")
            .When(x => x.Criteria is not null);
        RuleFor(x => x.Criteria!.OrganizationType).OrganizationType()
            .OverridePropertyName("OrganizationType")
            .When(x => x.Criteria is not null);
        RuleFor(x => x.Criteria!.IdentifierValue).OrganizationIdentifierValue()
            .OverridePropertyName("IdentifierValue")
            .When(x => x.Criteria is not null);
    }
}
