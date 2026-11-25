using FluentValidation;

namespace Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;

public sealed class FindPossibleDuplicateIncidentsQueryValidator : AbstractValidator<FindPossibleDuplicateIncidentsQuery>
{
    public FindPossibleDuplicateIncidentsQueryValidator()
    {
        // The same limit as the incident's own CFS number (IncidentDetails.Validate).
        RuleFor(x => x.CfsNumber)
            .MaximumLength(30).WithMessage("CFS number must not exceed 30 characters.");
    }
}
