using FluentValidation;
using Modules.Records.Application.Common.Paging;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentsPage;

public sealed class GetIncidentsPageQueryValidator : AbstractValidator<GetIncidentsPageQuery>
{
    public GetIncidentsPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField).Must(IncidentListSortFields.All.Contains).WithMessage("Unknown sort column.");
        RuleFor(x => x.Filter!).SetValidator(new IncidentListFilterValidator()).When(x => x.Filter is not null);
    }
}

public sealed class GetDeletedIncidentsPageQueryValidator : AbstractValidator<GetDeletedIncidentsPageQuery>
{
    public GetDeletedIncidentsPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField).Must(IncidentListSortFields.All.Contains).WithMessage("Unknown sort column.");
        RuleFor(x => x.Filter!).SetValidator(new IncidentListFilterValidator()).When(x => x.Filter is not null);
    }
}

public sealed class IncidentListFilterValidator : AbstractValidator<IncidentListFilter>
{
    public IncidentListFilterValidator()
    {
        RuleFor(x => x.IncidentNumContains).MaximumLength(50);
        RuleFor(x => x.StatusContains).MaximumLength(50);
    }
}
