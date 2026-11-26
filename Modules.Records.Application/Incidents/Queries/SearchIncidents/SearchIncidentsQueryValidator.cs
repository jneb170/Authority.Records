using FluentValidation;
using Modules.Records.Application.Common.Paging;

namespace Modules.Records.Application.Incidents.Queries.SearchIncidents;

public sealed class SearchIncidentsQueryValidator : AbstractValidator<SearchIncidentsQuery>
{
    /// <summary>A search term, not a pasted report. The name search allows the same.</summary>
    public const int MaxTermLength = 100;

    public SearchIncidentsQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Term).MaximumLength(MaxTermLength);
    }
}
